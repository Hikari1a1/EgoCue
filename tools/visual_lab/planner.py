"""Plan commands, then locate objects and scene regions in the supplied camera image."""
import argparse
import base64
from functools import lru_cache
from hashlib import sha256
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
import re
import time
import threading
from urllib.request import Request, urlopen
from PIL import Image, ImageDraw
import numpy as np
from scipy import ndimage

PROMPT = """你把用户的指令译成虚拟人逐步执行的动作。返回 JSON {"steps":[...]}，用最少的动作忠实表达原句，严格遵守否定词和先后顺序。逐步只填写适用字段。
walk=走到目标旁，已经包含面向目标。用户要求跑时才附加 run:true。look=原地看向目标。orbit=围着目标绕圈，填写 count 圈数、direction（顺时针 cw，逆时针 ccw），只有要求绕圈才使用。上述三种动作填写 target，使用英文短名词，例如 green door 或 left corner。「我」是场内另一人，名为 person。
只有指令正好要求下列普通动作时，gesture 才填写 name。从这里选：
wave 挥手，nod 点头，shake_head 摇头，bow 鞠躬，shrug 耸肩，think 思考，stretch 伸懒腰，clap 鼓掌，cheer 欢呼，point 指向，cross_arms 抱臂，look_around 环顾，yawn 打哈欠，sway 摇摆，hands_on_hips 叉腰，squat 蹲下再起身，raise_arms 举双手，raise_left_arm 举左手，raise_right_arm 举右手，arms_forward 向前伸手，pick_up 弯腰假装拿起或搬起物体再站直，photo_pose 摆合照姿势，step_back 后退一步。
motion=根据文字现场生成的身体动作。把用户的身体动作直译成一条英文 description，保留左右、身体部位、接触位置和朝向。只翻译，不补写没要求的动作，不换成相近的普通动作，也不要把一个完整姿势拆成几步。词表中没有的动作、用具体方式描述的动作，直接用 motion。需要重复时填写 count，description 写一次动作。需要朝向物体时先输出 look。
photo=拍照，合影前需要走到对方身边并摆一个姿势。wait=等待，只在指定等待时长时使用，填写 seconds。动作做完自然停下。
例如「走到黄椅子旁，假装把它拿起来」-> {"steps":[{"op":"walk","target":"yellow chair"},{"op":"gesture","name":"pick_up"}]}
例如「别走，向右边看，然后点个头」-> {"steps":[{"op":"look","target":"right spot"},{"op":"gesture","name":"nod"}]}
例如「双手举到胸前比个爱心」-> {"steps":[{"op":"motion","description":"A person brings both hands together at chest height to form a heart shape."}]}
例如「把左手搭在右肩上，右手自然垂下」-> {"steps":[{"op":"motion","description":"A person rests their left hand on their right shoulder, with their right arm hanging at their side."}]}
没有能执行的动作就返回 {"steps":[]}。"""

REGION_GUIDANCE = """
墙、地板、空地、角落、阴影或光斑也能作为 walk 或 look 的 target。为这类场景目标附加 region：wall（墙面），floor（地板或可站立的空地），corner（墙角），surface（其他可见区域）。target 保留方位和视觉特征。有场景目标时要填写 target。
例如「走到左边靠墙的空地」-> {"steps":[{"op":"walk","target":"open floor near the left wall","region":"floor"}]}
例如「原地看着右边那堵墙」-> {"steps":[{"op":"look","target":"right wall","region":"wall"}]}
例如「别走，面向右前方的墙角」-> {"steps":[{"op":"look","target":"front right corner","region":"corner"}]}
"""

TURN_GUIDANCE = """
只有指令单纯指定转动朝向，没有提到场景区域或物体时，才用 look 加 angle（相对当前朝向，右为正，左为负）。例如「转过身」是 {"steps":[{"op":"look","angle":180}]}。
"""

GESTURES = 'wave nod shake_head bow shrug think stretch clap cheer point cross_arms look_around yawn sway hands_on_hips squat raise_arms raise_left_arm raise_right_arm arms_forward pick_up photo_pose step_back'.split()
KICK_GUIDANCE = """
踢是 motion。如果要求朝向目标就先 look，没有指定目标就直接做 motion。
例如「朝着蓝箱踢三脚」对应
{"steps":[{"op":"look","target":"blue box"},{"op":"motion","description":"A person makes one forward kick with their right leg, then sets their foot down.","count":3}]}。尊重否定。"""
STEP_SCHEMA = {
    'type': 'object',
    'properties': {
        'op': {'enum': ['walk', 'look', 'orbit', 'gesture', 'motion', 'photo', 'wait']},
        'target': {'type': 'string'},
        'region': {'enum': ['wall', 'floor', 'corner', 'surface']},
        'angle': {'type': 'integer'},
        'run': {'type': 'boolean'},
        'direction': {'enum': ['cw', 'ccw']},
        'name': {'enum': GESTURES},
        'description': {'type': 'string'},
        'count': {'type': 'integer'},
        'seconds': {'type': 'integer'},
    },
    'required': ['op'],
    'additionalProperties': False,
}
PLAN_SCHEMA = {
    'type': 'object', 'properties': {'steps': {'type': 'array', 'items': STEP_SCHEMA}},
    'required': ['steps'], 'additionalProperties': False,
}

class InvalidModelResponse(ValueError):
    pass

QWEN_PORT = int(os.environ.get('AIRI_QWEN_PORT', '8840'))
vision_initialized = threading.Event()
STATIONARY_PREFIX = re.compile(r'^(?:请\s*)?(?:别|不要|不许)\s*(?:走动|走路|移动|挪步)[，,、。；;]\s*')
PLAIN_GESTURES = {
    '挥手': 'wave', '挥挥手': 'wave', '点头': 'nod', '点点头': 'nod', '点个头': 'nod',
    '摇头': 'shake_head', '摇摇头': 'shake_head', '鞠躬': 'bow', '鞠个躬': 'bow',
    '鼓掌': 'clap', '拍拍手': 'clap', '耸肩': 'shrug', '叉腰': 'hands_on_hips',
}
ORBIT_TARGETS = {
    '茶几': 'coffee table', '咖啡桌': 'coffee table', '桌子': 'table',
    '餐桌': 'dining table', '沙发': 'sofa', '椅子': 'chair',
    '书架': 'bookshelf', '我': 'person', '冲浪商店': 'surf shop',
}
ORBIT_REQUEST = re.compile(
    r'(?:(顺时针|逆时针)\s*)?(?:绕着?|围着|围绕)([^，,。！？!?]{1,24}?)'
    r'(?:(顺时针|逆时针)\s*)?(走|跑|转)(?:上|整整|整)?([一二两三四五六七八1-8])(?:整)?圈')
TURN_REQUEST = re.compile(r'(?:原地)?(?:转身|转个身|转过身|转过去|向后转|往后转|掉头)')
QUOTED_REPLY = re.compile(r'^(?:请\s*)?(?:你\s*)?(?:原样|照原样|一字不差地)(?:说|念)[：:]\s*(.+)$')
REFLECTION_QUESTION = re.compile(r'^(?:你觉得|你认为|为什么)[^。！？!?]{1,200}[？?]$')
REFLECTION_FOLLOWUP = re.compile(r'^(?:我(?:刚才|最近|有时)|刚才|最近|有时|突然)[^。！？!?]{1,160}[，,]\s*为什么[^。！？!?]{1,100}[？?]$')
LOOK_REQUEST = re.compile(
    r'(?:原地)?(?:看向|望向|朝向|面向)(?:我|窗户|门|书架|茶几|沙发|桌子|冲浪商店)')
SPEECH_CLAUSE = re.compile(
    r'([，,、；;]\s*(?:然后|接着|最后|再)?|然后|接着|最后)\s*'
    r'(?:请\s*)?(?:(?:跟|对|向)我)?(?:说(?:一声|一句)?|念(?:一遍)?|告诉我)\s*[:：]?\s*(\S.+)$')


def trailing_speech(command):
    clause = SPEECH_CLAUSE.search(command)
    if clause is None:
        return None, None
    return clause, plain_action(command[:clause.start()])


def plain_action(text):
    text = re.sub(r'^请\s*', '', text.strip().rstrip('吧。！! .'))
    parts = re.split(r'[，,、；;]|然后|接着', STATIONARY_PREFIX.sub('', text))
    gestures = [PLAIN_GESTURES.get(re.sub(r'^(?:请|先|再|最后|(?:在)?原地)+', '', part.strip()))
                for part in parts]
    if gestures and all(gestures):
        return [{'op': 'gesture', 'name': gesture} for gesture in gestures]
    if TURN_REQUEST.fullmatch(text):
        return [{'op': 'look', 'angle': 180}]
    orbit = ORBIT_REQUEST.fullmatch(text)
    if orbit and orbit[2] in ORBIT_TARGETS and not (orbit[1] and orbit[3] and orbit[1] != orbit[3]):
        direction = 'cw' if (orbit[1] or orbit[3]) == '顺时针' else 'ccw'
        count = '一二两三四五六七八'.find(orbit[5])
        count = int(orbit[5]) if count < 0 else (1, 2, 2, 3, 4, 5, 6, 7, 8)[count]
        step = {'op': 'orbit', 'target': ORBIT_TARGETS[orbit[2]], 'direction': direction, 'count': count}
        if orbit[4] == '跑':
            step['run'] = True
        return [step]
    return None

def ask(messages, limit, schema=None):
    payload = {
        'messages': messages, 'temperature': 0, 'max_tokens': limit,
        'response_format': {'type': 'json_object'},
    }
    if schema:
        payload['response_format'] = {'type': 'json_object', 'schema': schema}
    req = Request(f'http://127.0.0.1:{QWEN_PORT}/v1/chat/completions',
                  data=json.dumps(payload).encode(), headers={'Content-Type': 'application/json'})
    with urlopen(req, timeout=16) as result:
        choice = json.load(result)['choices'][0]
    if choice.get('finish_reason') == 'length':
        raise InvalidModelResponse('Model reached the response limit')
    try:
        value = json.loads(choice['message']['content'])
    except (json.JSONDecodeError, TypeError) as exc:
        raise InvalidModelResponse('Model returned invalid JSON') from exc
    if not isinstance(value, dict):
        raise InvalidModelResponse('Model did not return a JSON object')
    return value

@lru_cache(maxsize=32)
def plan(command):
    start = time.monotonic()
    request = command.strip()
    if (QUOTED_REPLY.fullmatch(request) or REFLECTION_QUESTION.fullmatch(request)
            or REFLECTION_FOLLOWUP.fullmatch(request)):
        return []
    _, before_speech = trailing_speech(command)
    if before_speech is not None:
        return before_speech
    direct = plain_action(command)
    if direct is not None:
        return direct
    # A replacement destination cancels an explicitly negated earlier destination.
    requested = re.sub(r'^(?:请\s*)?(?:别|不要)\s*(?:去|走到|跑到)[^，,。]+[，,]\s*(?=去|走到|跑到)', '', command)
    guidance = KICK_GUIDANCE if re.search(r'踢|\bkick\w*\b', command, re.IGNORECASE) else ''
    if re.search(r'墙|地板|地面|地毯|空地|角落|光斑|亮光|阴影|\b(?:wall|floor|ground|corner|shadow|open space|rug|carpet)\b', command, re.IGNORECASE):
        guidance += REGION_GUIDANCE
    elif re.search(r'转身|转过身|掉头|往[左右后]转|向[左右后]转|\bturn\b', command, re.IGNORECASE):
        guidance += TURN_GUIDANCE
    attempts = (
        (400, ''),
        (768, '\n只输出一份简短的 JSON。词表中没有的动作使用 motion 和英文动作描述。'),
    )
    for token_budget, suffix in attempts:
        try:
            result = ask([{'role': 'system', 'content': PROMPT + guidance + suffix},
                          {'role': 'user', 'content': requested}], token_budget, PLAN_SCHEMA)
            steps = result.get('steps')
            if not isinstance(steps, list) or len(steps) > 12:
                raise InvalidModelResponse('Invalid plan length')
            break
        except InvalidModelResponse as exc:
            print(f'Invalid plan: {exc}', flush=True)
    else:
        raise InvalidModelResponse('Could not generate a valid plan after retrying')
    clean = []
    group_photo = bool(re.search(r'合影|合照|一起拍照', requested))
    direction = set(re.findall(r'逆时针|顺时针', requested))
    run_to_person = bool(re.search(r'^(?:请)?跑(?:到我|过来|向我)', requested))
    run_laps = bool(re.search(r'跑\s*(?:整整)?[一二两三四五六七八九十\d]+\s*圈', requested))
    for step in steps:
        custom_gesture = step['op'] == 'gesture' and bool(step.get('description', '').strip())
        if custom_gesture:
            # Preserve details the planner supplied instead of playing the stock caption.
            step['op'] = 'motion'
            step.pop('name', None)
        if step.get('target') in {'self', 'me', 'user', 'player', 'I'}:
            step['target'] = 'person'
        if step['op'] == 'look' and 'angle' in step and 'target' not in step:
            step.pop('region', None)
        else:
            step.pop('angle', None)
        if step['op'] in {'walk', 'look'} and 'target' in step and 'region' not in step:
            # Small models sometimes omit the metadata for simple surfaces.
            for region, pattern in (
                ('corner', r'\bcorner\b'),
                ('floor', r'\b(?:floor|ground|open area|open space|carpeted area|rug|carpet)\b'),
                ('wall', r'\bwall(?: face)?$'),
                ('surface', r'\b(?:spot|shadow|patch of light)\b'),
            ):
                if re.search(pattern, step['target'], re.IGNORECASE):
                    step['region'] = region
                    break
        if step['op'] not in {'walk', 'orbit', 'look'}:
            step.pop('target', None)
        if step['op'] not in {'walk', 'look'}:
            step.pop('region', None)
        if step['op'] == 'motion':
            description = step.get('description', '').strip()
            if re.search(r'[\u3400-\u9fff]', description):
                description = ask([{'role': 'system', 'content': 'Translate the body movement into an English motion caption. Return only {"description":"English text"}.'},
                                   {'role': 'user', 'content': description}], 100,
                                  {'type': 'object', 'properties': {'description': {'type': 'string'}},
                                   'required': ['description'], 'additionalProperties': False})['description'].strip()
            if not description or len(description) > 500:
                raise InvalidModelResponse('Invalid motion description')
            if step.get('count', 1) > 1:
                description = re.sub(r'\b(?:two|three|four|five|six|seven|eight|[2-8])(\s+(?:\w+\s+)?)(kicks)\b',
                                     r'one\1kick', description, flags=re.IGNORECASE)
            step['description'] = description
            if custom_gesture and clean and step == clean[-1]:
                continue
        if step['op'] == 'orbit' and len(direction) == 1:
            step['direction'] = 'ccw' if '逆时针' in direction else 'cw'
        if step['op'] == 'orbit' and run_laps:
            step['run'] = True
        if (step['op'] == 'walk' and group_photo
                and step.get('target') in {'opposite side', 'other side'}):
            step['target'] = 'person'
        if step['op'] == 'walk' and step.get('target') == 'person' and run_to_person:
            step['run'] = True
        if (step.get('name') == 'photo_pose' and len(clean) >= 2
                and clean[-1]['op'] == 'photo' and clean[-2].get('name') == 'photo_pose'):
            continue
        if (clean and step['op'] == 'walk' and clean[-1]['op'] == 'walk'
                and step.get('target') == clean[-1].get('target')):
            continue
        if step['op'] == 'photo' and (not clean or clean[-1]['op'] not in {'gesture', 'motion'}):
            clean.append({'op': 'gesture', 'name': 'photo_pose'})
        clean.append(step)
    print(f'plan {time.monotonic()-start:.2f}s {command!r}: {clean}', flush=True)
    return clean

def locate_in_frame(image, target, guidance):
    start = time.monotonic()
    fields = {'visible': {'type': 'boolean'}, 'x': {'type': 'integer'}, 'y': {'type': 'integer'}}
    schema = {'type': 'object', 'properties': fields, 'required': list(fields), 'additionalProperties': False}
    question = (
        f'Look at this image. Is any part of the {target} visible, even at the edge? '
        'In JSON first set visible to true or false. If false set x and y to -1. '
        f'If true, {guidance} Return x and y from 0 to 1000, origin top left. Only return the JSON.'
    )
    try:
        reply = ask([{'role': 'user', 'content': [image, {'type': 'text', 'text': question}]}], 85, schema)
        if type(reply['visible']) is not bool:
            raise ValueError('Invalid visibility result')
        point = (reply['x'], reply['y'])
    except (ValueError, KeyError):
        return None
    print(f'ground {time.monotonic()-start:.2f}s {target!r}: {reply}', flush=True)
    if reply['visible'] is False:
        return False, None
    if not all(type(axis) is int and 0 <= axis <= 1000 for axis in point):
        return None
    return True, point


def ground(image, target):
    guidance = ('point at the visible chest or torso, below any marker.' if target == 'person'
                else 'give a point on the visible target itself.')
    result = locate_in_frame(image, target, guidance)
    point = result[1] if result is not None else None
    if point is None or point == (0, 0):
        return None
    if not verify_marked_target(image['image_url']['url'], target, point):
        return None
    return point


@lru_cache(maxsize=96)
def verify_marked_target(image_url, target, point):
    schema = {'type': 'object', 'properties': {'object': {'type': 'string'}},
              'required': ['object'], 'additionalProperties': False}
    frame = Image.open(io.BytesIO(base64.b64decode(image_url.split(',', 1)[1]))).convert('RGB')
    x, y = point[0] * frame.width / 1000, point[1] * frame.height / 1000
    ImageDraw.Draw(frame).ellipse((x - 9, y - 9, x + 9, y + 9), outline=(245, 25, 235), width=2)
    crop = frame.crop((max(0, x - 145), max(0, y - 101.5), min(frame.width, x + 145), min(frame.height, y + 101.5)))
    # The recognition request does not know which object we are trying to find.
    question = ('What surface or object is directly under the center of the magenta ring in this real-time game image? '
                'Ignore the ring and name the actual object in 1 to 5 words. If a part of furniture is in the ring, '
                'name the type of the furniture. Give only the JSON object.')
    def inspect(image, question, schema):
        message = io.BytesIO()
        image.save(message, format='JPEG', quality=85)
        marked = {'type': 'image_url', 'image_url': {'url': 'data:image/jpeg;base64,' +
                                                       base64.b64encode(message.getvalue()).decode('ascii')}}
        return ask([{'role': 'user', 'content': [marked, {'type': 'text', 'text': question}]}], 55, schema)

    try:
        reply = inspect(crop, question, schema)
    except InvalidModelResponse:
        return False
    label = reply.get('object', '')
    if not isinstance(label, str) or not label.strip():
        return False
    matches = matches_named_target(label, target)
    if not matches and re.search(r'\b(shop|store|building|cabin|house|kiosk|restaurant)\b', target, re.I):
        # A tight crop can miss the rest of a building, including its entrance and signage.
        schema['properties']['matches'] = {'type': 'boolean'}
        schema['required'].append('matches')
        question = ('Name the actual object at the center of the small magenta circle in this picture, ignoring the marker itself. '
                    f'A nearby object does not count. Is the marked object a {target}? Use matches=false if it is something '
                    'else or you cannot tell. Reply with JSON containing object and matches.')
        try:
            detail = inspect(frame, question, schema)
            matches = detail.get('matches') is True or detail.get('object', '').lower().strip() == target.lower().strip()
        except InvalidModelResponse:
            pass
    print(f'confirm {target!r} at {point}: {label!r}, accepted={matches}', flush=True)
    return matches


@lru_cache(maxsize=256)
def matches_named_target(label, target):
    def words(value):
        return re.sub(r'\W+', ' ', value.lower()).strip()

    label, target = words(label), words(target)
    if label == target:
        return True
    if label in {'unknown', 'unclear', 'none', 'object', 'background'}:
        return False
    schema = {'type': 'object', 'properties': {'matches': {'type': 'boolean'}},
              'required': ['matches'], 'additionalProperties': False}
    instruction = ('Check whether the recognized object describes the requested target or one of its actual parts. '
                   'Return false for objects that could simply be nearby or unrelated. An architectural part can '
                   'match its building. A wall is not a piece of furniture. Return only {"matches":true} or {"matches":false}.')
    examples = (
        ('Recognized: cushion. Requested: sofa.', True),
        ('Recognized: wall. Requested: sofa.', False),
        ('Recognized: bookshelf. Requested: sofa.', False),
        ('Recognized: porch. Requested: shop.', True),
        ('Recognized: chair. Requested: coffee table.', False),
        ('Recognized: glass window. Requested: window.', True),
    )
    question = f'Recognized: {label}. Requested: {target}.'
    try:
        return ask(example_messages(instruction, examples, question, 'matches'), 32, schema).get('matches') is True
    except InvalidModelResponse:
        return False


def ground_region(image, target, region):
    guidance = {
        'floor': 'Choose a clear, reachable patch on the ground. Avoid furniture, people, walls and sky.',
        'wall': 'Choose a point on the visible wall face. Avoid furniture, floor and sky.',
        'corner': 'Choose where the two walls meet, preferably near the base.',
        'surface': 'Choose a point inside the described visible region or mark on a surface.',
    }
    result = locate_in_frame(image, target, guidance[region] + ' Left and right refer to the image.')
    return result[1] if result is not None else None

def warm_vision():
    """Initialize the image inference path while the game loads."""
    frame = io.BytesIO()
    Image.new('RGB', (640, 384), '#404040').save(frame, format='JPEG')
    image = {
        'type': 'image_url',
        'image_url': {'url': 'data:image/jpeg;base64,' + base64.b64encode(frame.getvalue()).decode('ascii')},
    }
    while not vision_initialized.is_set():
        try:
            if locate_in_frame(image, 'chair', 'give a point on the visible chair.') is not None:
                vision_initialized.set()
                return
        except OSError as error:
            print(f'Vision warm-up unavailable: {error}', flush=True)
        time.sleep(.5)


def color_point(image, target):
    # Segment plain colored props in the camera image. The caller still checks
    # that the pixel ray hits a prop instead of scenery or a person.
    match = re.fullmatch(r'(red|blue|green|white) (?:box|crate|block|cube|square)', target.lower().strip())
    if match is None:
        return None
    raw = base64.b64decode(image['image_url']['url'].split(',', 1)[1])
    with Image.open(io.BytesIO(raw)) as frame:
        rgb = np.asarray(frame.convert('RGB'), dtype=np.int16)
    r, g, b = rgb.transpose(2, 0, 1)
    if match[1] == 'red':
        mask = (r - g >= 38) & (r - b >= 30) & (r > 70)
    elif match[1] == 'blue':
        mask = (b - r >= 60) & (b - g >= 45) & (b >= 1.37 * g)
    elif match[1] == 'green':
        mask = (g - r >= 23) & (g - b >= 15) & (g > 65)
    else:
        mask = (r >= 145) & (abs(g - r) <= 14) & (abs(b - r) <= 22)
    labels, count = ndimage.label(ndimage.binary_opening(mask, iterations=2))
    if not count:
        return None
    sizes = np.bincount(labels.ravel())
    sizes[0] = 0
    component = sizes.argmax()
    if sizes[component] < max(100, mask.size // 1200):
        return None
    region = labels == component
    # Treat the image edges as boundaries. Otherwise close, partly cropped props
    # can produce a point right at the edge instead of inside the visible face.
    interior = ndimage.distance_transform_edt(np.pad(region, 1))[1:-1, 1:-1]
    y, x = np.unravel_index(interior.argmax(), region.shape)
    return round((x + .5) * 1000 / mask.shape[1]), round((y + .5) * 1000 / mask.shape[0])

def solve(body):
    content = body['messages'][-1]['content']
    command = next(part['text'] for part in content if part['type'] == 'text')
    image = next(part for part in content if part['type'] == 'image_url')
    try:
        steps = [step.copy() for step in plan(command)]
    except InvalidModelResponse:
        return {'steps': [], 'search': False, 'message': '没能生成可执行的指令，试试把动作拆开说。'}
    located = set(body.get('located', []))
    locations = {}
    for step in steps:
        target = step.get('target')
        region = step.get('region')
        if target is None or (f'{region}:{target}' if region else target) in located:
            continue
        key = (target, region)
        if key not in locations:
            source = 'vlm'
            if region:
                pixel = ground_region(image, target, region)
            else:
                pixel = color_point(image, target)
                if pixel:
                    source = 'color'
                else:
                    pixel = ground(image, target)
            locations[key] = (*pixel, source) if pixel is not None else None
        if locations[key] is not None:
            x, y, source = locations[key]
            step.update(x=x, y=y, source=source)
    return {'steps': steps, 'search': False}

def example_messages(prompt, examples, text, key):
    messages = [{'role': 'system', 'content': prompt}]
    for source, result in examples:
        messages.extend((
            {'role': 'user', 'content': source},
            {'role': 'assistant', 'content': json.dumps({key: result}, ensure_ascii=False)},
        ))
    messages.append({'role': 'user', 'content': text})
    return messages

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path != '/ready':
            self.send_error(404)
            return
        if not vision_initialized.is_set():
            self.send_error(503, 'Qwen is warming up')
            return
        try:
            with urlopen(f'http://127.0.0.1:{QWEN_PORT}/health', timeout=1) as upstream:
                if json.load(upstream).get('status') != 'ok':
                    raise ValueError('Qwen not ready')
        except (OSError, ValueError):
            self.send_error(503, 'Qwen unavailable')
            return
        self.respond(b'{"status":"ok"}', 'application/json')

    def do_POST(self):
        if self.path != '/v1/chat/completions':
            self.send_error(404)
            return
        try:
            body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
            response = {'choices': [{'message': {'content': json.dumps(solve(body))}}]}
            data = json.dumps(response).encode()
        except (ValueError, KeyError, TypeError, OSError) as exc:
            print(f'planner failed: {exc}', flush=True)
            self.send_error(502, 'Planner could not process the instruction')
            return
        self.respond(data, 'application/json')

    def respond(self, data, content_type):
        self.send_response(200)
        self.send_header('Content-Type', content_type)
        self.send_header('Content-Length', str(len(data)))
        self.end_headers()
        try:
            self.wfile.write(data)
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--port', type=int, default=8841)
    parser.add_argument('--warm-vision', action='store_true')
    args = parser.parse_args()
    if args.warm_vision:
        threading.Thread(target=warm_vision, daemon=True).start()
    else:
        vision_initialized.set()
    ThreadingHTTPServer(('127.0.0.1', args.port), Handler).serve_forever()
