using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AiWorld.Agents;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.Networking;

namespace AiWorld.VisualLab
{
    public sealed partial class VisualLab : MonoBehaviour
    {
        public AvatarRig body;
        public Transform player, red, blue;
        public Camera eyes, observer, playerView;
        public CharacterController playerController;
        public Animator playerAnimator;
        public OptionalSpeech speech;
        public bool indoor;
        public AnimationCurve beachShore;
        public AudioSource beachAmbience;
        public Vector3 beachLook;
        bool AtBeach => beachShore != null && beachShore.length > 0;

        [SerializeField] string endpoint = "http://127.0.0.1:8843/v1/chat/completions";
        const string Instructions = @"You control a humanoid in a simple room. Follow the Chinese or English instruction precisely and return ONLY a JSON object with a steps array. Each step has op and optional x,y,name,count,direction,run,seconds. Supported ops:
walk: approach object/person or visible spot. x,y are image coordinates on a 0..1000 scale, origin top left. Mark the center of the requested object, person or spot, not somewhere beside it. run=true if requested.
look: turn toward the location at x,y.
orbit: x,y at center of person/object; count integer 1..8; direction 'cw' for clockwise/顺时针, 'ccw' for counterclockwise/逆时针, viewed from overhead. '我' or 'me' is the other person, never the robot/camera.
gesture: name from wave, nod, shake_head, bow, shrug, think, stretch, clap, cheer, point, cross_arms, look_around, yawn, sway, hands_on_hips, squat, raise_arms, raise_left_arm, raise_right_arm, arms_forward, pick_up, photo_pose, step_back. Optional seconds 1..6. You may combine gestures in order. Use pick_up when asked to mime picking up or lifting something. Use photo_pose or another requested pose for photo tasks.
photo: takes a photo of both avatars, no coordinates. For 'run over and take a picture' return walk at the person, then look at the person, then a gesture, then photo. If told 'don't move', never add walk or orbit.
wait: seconds 1..6. stop: cancel. If a required target cannot be seen, return {""steps"":[],""search"":true}. If task is unsupported or nothing should be done, return {""steps"":[],""search"":false}. Do not invent a visible target or action. Follow ordered, repeated, and negative instructions. No real object manipulation. For gestures with no location specified, no coordinates are necessary. Coordinate pairs are valid only for the attached image. Example format {""steps"":[{""op"":""walk"",""x"":400,""y"":520},{""op"":""gesture"",""name"":""wave""}]}.";
        static readonly HashSet<string> Allowed = new() { "wave", "nod", "shake_head", "bow", "shrug", "think", "stretch", "clap", "cheer", "point", "cross_arms", "look_around", "yawn", "sway", "hands_on_hips", "squat", "raise_arms", "raise_left_arm", "raise_right_arm", "arms_forward", "pick_up", "photo_pose", "step_back" };
        readonly List<float> frameTimes = new();
        readonly List<JObject> execution = new();
        NavMeshAgent nav;
        RenderTexture eyeTexture;
        Texture2D image, lastFrame;
        Font interfaceFont;
        GUIStyle labelStyle, inputStyle, buttonStyle;
        string command = "", status = "正在连接 ARDY…", directory, taskId;
        Coroutine active;
        float now, firstAction, taskDeadline, motionStart, observedAngle;
        bool stepOk, testMode;
        Vector3? currentTarget;
        float nextPoll;
        Vector3 avatarStart, playerStart, redStart, blueStart;
        Quaternion avatarStartRotation;
        int photoSerial;
        string proof, latestPhoto;
        float pathLength;
        float originYaw;
        string taskText;
        bool commandOpen, focusCommand, showEyes;
        float pitch, verticalSpeed;
        bool checkServiceReady;
        bool visionReady;

        void Start()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            nav = GetComponent<NavMeshAgent>();
            nav.radius = .26f;
            nav.height = 1.65f;
            nav.speed = 1.35f;
            nav.acceleration = 5f;
            nav.angularSpeed = 360f;
            nav.stoppingDistance = .07f;
            if (!NavMesh.SamplePosition(transform.position, out var spawn, .65f, NavMesh.AllAreas))
                throw new InvalidOperationException("Visual Lab spawn is outside the NavMesh");
            transform.position = spawn.position;
            avatarStart = spawn.position;
            avatarStartRotation = transform.rotation;
            nav.enabled = true;
            nav.Warp(spawn.position);
            Debug.Log($"[VisualLab] NavMesh ready: {nav.isOnNavMesh}");
            playerStart = player.position;
            if (red) redStart = red.position;
            if (blue) blueStart = blue.position;
            var args = Environment.GetCommandLineArgs();
            var i = Array.IndexOf(args, "-labData");
            directory = i >= 0 && i + 1 < args.Length ? args[i + 1] : Path.Combine(Application.persistentDataPath, "VisualLab");
            var api = Array.IndexOf(args, "-labVision");
            if (api >= 0 && api + 1 < args.Length) endpoint = args[api + 1];
            checkServiceReady = Array.IndexOf(args, "-labWaitForVision") >= 0;
            body.Live.UseLocalIdle = true;
            Directory.CreateDirectory(directory);
            testMode = Array.IndexOf(args, "-labTest") >= 0;
            if (testMode)
            {
                playerView.enabled = false;
                observer.enabled = true;
                Screen.SetResolution(1280, 760, FullScreenMode.Windowed);
                if (Array.IndexOf(args, "-labInspectIdle") >= 0)
                {
                    var centre = transform.position + Vector3.up * .87f;
                    var viewDirection = Vector3.ProjectOnPlane(observer.transform.position - centre, Vector3.up).normalized;
                    observer.transform.position = centre + viewDirection * 2.7f + Vector3.up * .35f;
                    observer.transform.LookAt(centre);
                    StartCoroutine(RecordIdle());
                }
            }
            else
            {
                var display = Screen.currentResolution;
                Screen.SetResolution(display.width, display.height, FullScreenMode.FullScreenWindow);
                ResetPlayerView();
                SetCommandOpen(AtBeach);
            }
            eyeTexture = new RenderTexture(640, 384, 24);
            image = new Texture2D(640, 384, TextureFormat.RGB24, false);
            lastFrame = new Texture2D(640, 384, TextureFormat.RGB24, false);
            interfaceFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "SimHei", "Arial" }, 15);
            if (checkServiceReady) StartCoroutine(CheckVisionReady());
            if (testMode) File.WriteAllText(Path.Combine(directory, "ready"), "unity started");
        }

        void Update()
        {
            if (status == "正在连接 ARDY…" && body.Live?.Available == true && (!checkServiceReady || visionReady))
                status = "Airi 已就绪";
            if (!testMode) UpdatePlayer();
            if (beachAmbience)
                beachAmbience.volume = Mathf.Lerp(.08f, .24f,
                    Mathf.InverseLerp(-7f, beachShore.Evaluate(player.position.x), player.position.z));
            if (active != null) frameTimes.Add(Time.unscaledDeltaTime * 1000f);
            if (testMode && Time.realtimeSinceStartup >= nextPoll)
            {
                nextPoll = Time.realtimeSinceStartup + .2f;
                var inbox = Path.Combine(directory, "inbox.json");
                if (File.Exists(inbox))
                {
                    var queued = JObject.Parse(File.ReadAllText(inbox));
                    File.Delete(inbox);
                    if ((bool?)queued["quit"] == true) Application.Quit();
                    else if ((bool?)queued["cancel"] == true) Cancel();
                    else Submit((string)queued["command"], queued);
                }
            }
        }

        void ResetPlayerView()
        {
            var heading = AtBeach ? beachLook - player.position : indoor ? new Vector3(.1f, 0f, 1f) * 5f - (player.position - playerStart) : transform.position - player.position;
            heading.y = 0;
            if (heading.sqrMagnitude > .01f) player.rotation = Quaternion.LookRotation(heading);
            pitch = 4;
            playerView.transform.localRotation = Quaternion.Euler(pitch, 0, 0);
            verticalSpeed = 0;
        }

        void SetCommandOpen(bool open)
        {
            commandOpen = open;
            focusCommand = open;
            Cursor.lockState = open ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = open;
            Keyboard.current?.SetIMEEnabled(open);
        }

        void UpdatePlayer()
        {
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;
            if (!Application.isFocused || keyboard == null) return;
            if (keyboard.f11Key.wasPressedThisFrame)
            {
                if (Screen.fullScreen) Screen.SetResolution(1280, 760, FullScreenMode.Windowed);
                else
                {
                    var display = Screen.currentResolution;
                    Screen.SetResolution(display.width, display.height, FullScreenMode.FullScreenWindow);
                }
            }
            if (keyboard.f3Key.wasPressedThisFrame) showEyes = !showEyes;
            if (keyboard.escapeKey.wasPressedThisFrame || (!commandOpen && keyboard.eKey.wasPressedThisFrame))
            {
                SetCommandOpen(!commandOpen);
                return;
            }
            if (commandOpen)
            {
                if (playerAnimator) playerAnimator.SetFloat("Speed", 0);
                return;
            }
            if (Cursor.lockState != CursorLockMode.Locked)
            {
                if (mouse != null && mouse.leftButton.wasPressedThisFrame) SetCommandOpen(false);
                return;
            }
            if (mouse != null)
            {
                var delta = mouse.delta.ReadValue() * .115f;
                player.Rotate(0, delta.x, 0);
                pitch = Mathf.Clamp(pitch - delta.y, -75, 75);
                playerView.transform.localRotation = Quaternion.Euler(pitch, 0, 0);
            }
            var movement = new Vector2(
                (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0),
                (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0));
            var moveSpeed = keyboard.leftShiftKey.isPressed ? 4.6f : 2.7f;
            var direction = player.rotation * new Vector3(movement.x, 0, movement.y).normalized;
            verticalSpeed = playerController.isGrounded ? -2f : Mathf.Max(-20, verticalSpeed - 18 * Time.deltaTime);
            var distance = (direction * moveSpeed + Vector3.up * verticalSpeed) * Time.deltaTime;
            if (AtBeach)
            {
                var position = player.position;
                distance.x = Mathf.Clamp(position.x + distance.x, -45f, 45f) - position.x;
                distance.z = Mathf.Clamp(position.z + distance.z, -17.2f,
                    Mathf.Min(10f, beachShore.Evaluate(position.x + distance.x) + 1.35f)) - position.z;
            }
            var hit = playerController.Move(distance);
            if ((hit & CollisionFlags.Below) != 0) verticalSpeed = -2f;
            var velocity = playerController.velocity;
            if (playerAnimator) playerAnimator.SetFloat("Speed", new Vector2(velocity.x, velocity.z).magnitude, .12f, Time.deltaTime);
        }

        void OnGUI()
        {
            labelStyle ??= new GUIStyle(GUI.skin.label) { font = interfaceFont, fontSize = 15 };
            inputStyle ??= new GUIStyle(GUI.skin.textField) { font = interfaceFont, fontSize = 15 };
            buttonStyle ??= new GUIStyle(GUI.skin.button) { font = interfaceFont, fontSize = 15 };
            GUI.depth = -10;
            if (!testMode && !commandOpen)
            {
                var center = new Vector2(Screen.width * .5f, Screen.height * .5f);
                GUI.Box(new Rect(center.x - 1, center.y - 1, 3, 3), GUIContent.none);
                GUILayout.BeginArea(new Rect(22, Screen.height - 81, 680, 62), GUI.skin.box);
                GUILayout.Label(status, labelStyle);
                GUILayout.Label("WASD 移动  ·  鼠标转向  ·  Shift 跑  ·  E 发指令", labelStyle);
                GUILayout.EndArea();
                if (!showEyes) return;
            }
            if (testMode || commandOpen)
            {
            GUILayout.BeginArea(new Rect(20, 18, 740, 154), GUI.skin.box);
            GUILayout.Label(testMode ? "Airi Visual Lab" : "向角色发指令  ·  Esc 返回游戏", labelStyle);
            GUILayout.Label(status, labelStyle);
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("instruction");
            command = GUILayout.TextField(command, 300, inputStyle, GUILayout.Width(405));
            if (focusCommand && Event.current.type == EventType.Repaint)
            {
                GUI.FocusControl("instruction");
                focusCommand = false;
            }
            var submit = GUILayout.Button("执行", buttonStyle, GUILayout.Width(62));
            if (GUILayout.Button("停止", buttonStyle, GUILayout.Width(62))) Cancel();
            if (GUILayout.Button("重置", buttonStyle, GUILayout.Width(62)))
            {
                Cancel();
                ResetScene(new JObject());
                proof = null;
                status = "已回到起点";
            }
            GUILayout.EndHorizontal();
            var enter = Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return && GUI.GetNameOfFocusedControl() == "instruction";
            if (submit || enter)
            {
                if (enter) Event.current.Use();
                if (!string.IsNullOrWhiteSpace(command))
                {
                    Submit(command, null);
                    if (!testMode) SetCommandOpen(false);
                }
            }
            using (new GUILayout.HorizontalScope())
            {
                GUILayout.Label(body.Live != null && body.Live.Available ? "ARDY 已连接" : "ARDY 正在连接", labelStyle);
                if (AtBeach && !testMode)
                {
                    if (GUILayout.Button("继续走动", buttonStyle, GUILayout.Width(92))) SetCommandOpen(false);
                    if (GUILayout.Button("退出游戏", buttonStyle, GUILayout.Width(92))) Application.Quit();
                }
            }
            GUILayout.EndArea();
            }
            if (showEyes && lastFrame && proof != null)
            {
                GUI.DrawTexture(new Rect(Screen.width - 252, 18, 232, 139), lastFrame);
                GUI.Label(new Rect(Screen.width - 252, 159, 240, 24), "角色第一人称", labelStyle);
            }
        }

        void Submit(string text, JObject options)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (active != null) Cancel();
            speech?.Cancel();
            taskText = text.Trim();
            taskId = (string)options?["id"] ?? DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            if ((bool?)options?["reset"] == true) ResetScene(options);
            execution.Clear();
            frameTimes.Clear();
            firstAction = motionStart = -1;
            observedAngle = pathLength = 0;
            proof = latestPhoto = null;
            currentTarget = null;
            now = Time.realtimeSinceStartup;
            originYaw = transform.eulerAngles.y;
            taskDeadline = now + 100;
            active = StartCoroutine(Run(text.Trim()));
        }

        void ResetScene(JObject options)
        {
            nav.Warp(avatarStart);
            transform.rotation = AtBeach ? avatarStartRotation : Quaternion.identity;
            if (red) red.position = (bool?)options["swap"] == true ? blueStart : redStart;
            if (blue) blue.position = (bool?)options["swap"] == true ? redStart : blueStart;
            playerController.enabled = false;
            player.position = (string)options["player"] switch {
                "left" => new Vector3(-4.2f, 0, 2.2f),
                "right" => new Vector3(4.2f, 0, -.3f),
                "behind" => new Vector3(3.2f, 0, -5.3f),
                _ => playerStart
            };
            playerController.enabled = true;
            if (!testMode) ResetPlayerView();
            Physics.SyncTransforms();
        }

        void Cancel()
        {
            if (active == null)
            {
                speech?.Cancel();
                return;
            }
            StopCoroutine(active);
            active = null;
            Halt();
            Finish("cancelled", "已停止");
        }

        void Halt()
        {
            if (body && body.Live != null) body.Live.CancelVisualLab();
            if (nav && nav.isOnNavMesh)
            {
                nav.Warp(transform.position);
                nav.updatePosition = nav.updateRotation = true;
                nav.ResetPath();
                nav.isStopped = true;
            }
        }

        IEnumerator Run(string text)
        {
            status = "正在看场景…";
            yield return null;
            if (text is "停止" or "停下" or "取消" or "stop")
            {
                Halt();
                MarkAction();
                Finish("stopped", "已停止");
                yield break;
            }
            if (checkServiceReady && !visionReady)
            {
                status = "Qwen 正在启动，已收到指令…";
                float until = Time.realtimeSinceStartup + 35f;
                while (!visionReady && Time.realtimeSinceStartup < until) yield return null;
                if (!visionReady)
                {
                    Finish("failed", "Qwen 没有就绪，请重新打开游戏");
                    yield break;
                }
                status = "正在看场景…";
            }
            JArray steps = null;
            Vector3[] targets = null;
            var located = new HashSet<string>();
            var observations = new Dictionary<string, List<(Vector3 point, string label, Collider collider)>>();
            Collider[] colliders = null;
            Vector3[][] routes = null;
            string problem = null;
            foreach (var yaw in SearchAngles())
            {
                byte[] jpg = Capture(yaw);
                var shot = Path.Combine(directory, $"{taskId}-view-{(int)yaw}.jpg");
                File.WriteAllBytes(shot, jpg);
                proof = shot;
                var payload = new JObject
                {
                    ["located"] = new JArray(located),
                    ["temperature"] = 0,
                    ["max_tokens"] = 450,
                    ["response_format"] = new JObject { ["type"] = "json_object" },
                    ["messages"] = new JArray(
                        new JObject { ["role"] = "system", ["content"] = Instructions },
                        new JObject { ["role"] = "user", ["content"] = new JArray(
                            new JObject { ["type"] = "image_url", ["image_url"] = new JObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpg) } },
                            new JObject { ["type"] = "text", ["text"] = text }) })
                };
                string reply;
                float started = Time.realtimeSinceStartup;
                using (var req = new UnityWebRequest(endpoint, "POST"))
                {
                    req.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(payload.ToString(Formatting.None)));
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    req.timeout = 18;
                    yield return req.SendWebRequest();
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        if (checkServiceReady) visionReady = false;
                        Finish("failed", "视觉服务请求失败 " + req.error);
                        yield break;
                    }
                    reply = req.downloadHandler.text;
                }
                JObject plan = Parse(reply);
                var candidate = plan?["steps"] as JArray;
                var sight = new JObject { ["event"] = "vision", ["yaw"] = yaw, ["ms"] = Ms(started), ["plan"] = plan, ["raw"] = plan == null ? reply : null, ["image"] = shot };
                execution.Add(sight);
                if (candidate == null || candidate.Count > 12)
                {
                    Finish("failed", "视觉模型没有返回可执行计划");
                    yield break;
                }
                if (candidate.Count == 0)
                {
                    if ((bool?)plan["search"] == true && Ms(now) < 10500) continue;
                    var explanation = (string)plan["message"];
                    if (!string.IsNullOrWhiteSpace(explanation))
                    {
                        Finish("unresolved", explanation);
                        yield break;
                    }
                    break;
                }
                targets = new Vector3[candidate.Count];
                colliders = new Collider[candidate.Count];
                routes = new Vector3[candidate.Count][];
                var currentView = new Dictionary<int, (Vector3 point, string label, Collider collider)>();
                for (int s = 0; s < candidate.Count; s++)
                {
                    string op = (string)candidate[s]["op"];
                    if (op is not ("walk" or "look" or "orbit")) continue;
                    if (op == "look" && candidate[s]["angle"] != null) continue;
                    if (!Project(candidate[s], op, out var point, out var label, out var collider)) continue;
                    var observation = (point, label, collider);
                    var key = TargetKey(candidate[s]);
                    if (key == null)
                    {
                        currentView[s] = observation;
                        continue;
                    }
                    if (!observations.TryGetValue(key, out var seen))
                    {
                        seen = new List<(Vector3, string, Collider)>();
                        observations.Add(key, seen);
                    }
                    if (!seen.Contains(observation)) seen.Add(observation);
                }

                located.Clear();
                var unresolved = new HashSet<string>();
                var projectedPosition = transform.position;
                bool allReady = true;
                bool previousRouteReady = true;
                problem = null;
                for (int s = 0; s < candidate.Count; s++)
                {
                    var step = candidate[s];
                    var op = (string)step["op"];
                    if (op is not ("walk" or "look" or "orbit") || (op == "look" && step["angle"] != null))
                        continue;
                    var key = TargetKey(step);
                    observations.TryGetValue(key ?? "", out var options);
                    if (key == null && currentView.TryGetValue(s, out var observation))
                        options = new List<(Vector3, string, Collider)> { observation };
                    bool moves = op is "walk" or "orbit";
                    bool accepted = false;
                    if (!moves || previousRouteReady)
                    {
                        if (options != null)
                        {
                            // Try earlier sightings too, in case this target was only visible
                            // before we found a route for the preceding step.
                            foreach (var option in options)
                            {
                                if (!TryMovementRoute(step, option.point, option.collider, projectedPosition, out var route))
                                {
                                    sight[$"unreachable_{s}"] = option.label;
                                    continue;
                                }
                                targets[s] = option.point;
                                colliders[s] = option.collider;
                                routes[s] = route;
                                sight[$"hit_{s}"] = option.label;
                                sight[$"point_{s}"] = Vec(option.point);
                                if (route != null)
                                {
                                    projectedPosition = route[route.Length - 1];
                                    sight[$"destination_{s}"] = Vec(projectedPosition);
                                }
                                accepted = true;
                                break;
                            }
                        }
                    }
                    if (accepted)
                    {
                        if (key != null) located.Add(key);
                        continue;
                    }
                    if (key != null) unresolved.Add(key);
                    var name = (string)step["target"] ?? "指定位置";
                    problem ??= options == null ? $"没找到目标 · {name}" : $"目标附近没有可达路线 · {name}";
                    allReady = false;
                    if (moves) previousRouteReady = false;
                }
                located.ExceptWith(unresolved);
                if (allReady) { steps = candidate; break; }
                if (Ms(now) > 10500) break;
            }
            if (steps == null)
            {
                Finish("unresolved", problem ?? "找不到可以执行的目标或动作");
                yield break;
            }
            if (HasMotion(steps) && !body.Live.Available)
            {
                status = "动作正在启动，已找到目标…";
                var connectLimit = Mathf.Max(Time.realtimeSinceStartup + 3f, now + 30f);
                while (!body.Live.Available && Time.realtimeSinceStartup < connectLimit) yield return null;
                if (!body.Live.Available)
                {
                    Finish("failed", "ARDY 未连接");
                    yield break;
                }
            }
            for (int s = 0; s < steps.Count; s++)
            {
                var step = steps[s];
                var op = (string)step["op"];
                var target = targets[s];
                bool movingTarget = colliders[s] && colliders[s].transform.IsChildOf(player);
                if (movingTarget)
                    target = player.position + Vector3.up * .9f;
                var row = new JObject { ["event"] = op, ["args"] = step.DeepClone(), ["start_ms"] = Ms(now), ["from"] = Vec(transform.position) };
                execution.Add(row);
                stepOk = false;
                var failure = $"未完成 {op}";
                switch (op)
                {
                    case "walk":
                        currentTarget = target;
                        var walkRoute = routes[s];
                        if (!movingTarget || TryMovementRoute(step, target, colliders[s], transform.position, out walkRoute))
                        {
                            row["destination"] = Vec(walkRoute[0]);
                            failure = "找到了目标，但没走到落脚点";
                            yield return Move(walkRoute, (bool?)step["run"] == true);
                        }
                        else failure = "找到了目标，但附近没有可到达的落脚点";
                        break;
                    case "look":
                        if ((float?)step["angle"] is float angle)
                            target = transform.position + Vector3.up * 1.55f +
                                Quaternion.Euler(0, Mathf.Clamp(angle, -180f, 180f), 0) * transform.forward * 3f;
                        yield return Face(target);
                        stepOk = true;
                        break;
                    case "orbit":
                        currentTarget = target;
                        var orbitRoute = routes[s];
                        if (!movingTarget || TryMovementRoute(step, target, colliders[s], transform.position, out orbitRoute))
                            yield return Orbit(orbitRoute, target, Mathf.Clamp((int?)step["count"] ?? 1, 1, 8),
                                (string)step["direction"] != "cw", (bool?)step["run"] == true);
                        else failure = "目标附近没有可达路线";
                        break;
                    case "gesture":
                        yield return Gesture((string)step["name"], Mathf.Clamp((float?)step["seconds"] ?? 2.6f, 1, 6),
                            row, s + 1 < steps.Count && (string)steps[s + 1]["op"] == "photo");
                        break;
                    case "motion":
                        var count = Mathf.Clamp((int?)step["count"] ?? 1, 1, 8);
                        var seconds = Mathf.Clamp((float?)step["seconds"] ?? 2.6f, 1.5f, 6f);
                        var repetitions = new JArray();
                        row["repetitions"] = repetitions;
                        for (int repeat = 0; repeat < count; repeat++)
                        {
                            var sample = new JObject();
                            repetitions.Add(sample);
                            yield return Gesture((string)step["description"], seconds, sample,
                                repeat == count - 1 && s + 1 < steps.Count && (string)steps[s + 1]["op"] == "photo",
                                described: true);
                            if (!stepOk) break;
                        }
                        break;
                    case "wait":
                        MarkAction();
                        yield return new WaitForSecondsRealtime(Mathf.Clamp((float?)step["seconds"] ?? 1f, 1, 6));
                        stepOk = true;
                        break;
                    case "photo":
                        MarkAction();
                        stepOk = latestPhoto != null || TakePhoto();
                        break;
                    case "stop":
                        MarkAction();
                        Halt();
                        stepOk = true;
                        break;
                }
                row["ok"] = stepOk;
                row["to"] = Vec(transform.position);
                row["ms"] = Ms(now);
                if (!stepOk)
                {
                    Halt();
                    Finish("failed", failure);
                    yield break;
                }
            }
            Finish("complete", "已完成");
        }

        IEnumerator CheckVisionReady()
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) yield break;
            string url = new Uri(uri, "/ready").AbsoluteUri;
            while (true)
            {
                if (!visionReady)
                {
                    using var request = UnityWebRequest.Get(url);
                    request.timeout = 2;
                    yield return request.SendWebRequest();
                    visionReady = request.result == UnityWebRequest.Result.Success;
                }
                yield return new WaitForSecondsRealtime(visionReady ? 1f : .25f);
            }
        }

        IEnumerator RecordIdle()
        {
            var animator = body.Animator;
            var leftArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            var rightArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            var leftElbow = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            var rightElbow = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            var started = Time.realtimeSinceStartup;
            var observations = new JArray();
            for (int i = 0; i < 17; ++i)
            {
                yield return new WaitForEndOfFrame();
                observations.Add(new JObject {
                    ["ms"] = Ms(started), ["connected"] = body.Live.Available,
                    ["live_weight"] = body.Live.Weight, ["live_frames"] = body.Live.VisualLabFrameSerial,
                    ["left_arm_deg"] = Vector3.Angle(leftElbow.position - leftArm.position, Vector3.down),
                    ["right_arm_deg"] = Vector3.Angle(rightElbow.position - rightArm.position, Vector3.down),
                    ["left_elbow"] = Vec(transform.InverseTransformPoint(leftElbow.position)),
                    ["right_elbow"] = Vec(transform.InverseTransformPoint(rightElbow.position))
                });
                if (i == 0 || i == 8 || i == 16)
                    ScreenCapture.CaptureScreenshot(Path.Combine(directory, $"idle-{i}.png"));
                yield return new WaitForSecondsRealtime(.25f);
            }
            File.WriteAllText(Path.Combine(directory, "idle.json"), observations.ToString(Formatting.None));
        }

        static JObject Parse(string response)
        {
            try
            {
                var raw = (string)JObject.Parse(response)["choices"]?[0]?["message"]?["content"];
                if (raw == null) return null;
                var a = raw.IndexOf('{');
                var b = raw.LastIndexOf('}');
                return a >= 0 && b > a ? JObject.Parse(raw.Substring(a, b - a + 1)) : null;
            }
            catch (JsonException) { return null; }
        }

        static bool HasMotion(JArray steps)
        {
            foreach (var step in steps)
                if ((string)step["op"] is "walk" or "orbit" or "gesture" or "motion") return true;
            return false;
        }

        float[] SearchAngles()
        {
            float[] angles = { 0f, 60f, -60f, 125f, -125f, 180f };
            if (!indoor) return angles;
            var eye = transform.position + Vector3.up * 1.55f;
            float Depth(float yaw)
            {
                var direction = Quaternion.Euler(8f, originYaw + yaw, 0) * Vector3.forward;
                return Physics.Raycast(eye, direction, out var hit, 8f, ~(1 << 8), QueryTriggerInteraction.Ignore)
                    ? hit.distance : 8f;
            }
            if (Depth(0) > 1.45f) return angles;
            // Keep the current view first. Beside a close wall or tall prop, scan
            // across the room before trying oblique views of the same obstruction.
            var scores = new Dictionary<float, float>();
            for (int i = 1; i < angles.Length; i++)
            {
                var angle = angles[i];
                scores.Add(angle, Depth(angle - 18f) + 2f * Depth(angle) + Depth(angle + 18f));
            }
            Array.Sort(angles, 1, angles.Length - 1, Comparer<float>.Create((a, b) => scores[b].CompareTo(scores[a])));
            return angles;
        }

        byte[] Capture(float yaw)
        {
            eyes.transform.position = transform.position + Vector3.up * 1.55f;
            eyes.transform.rotation = Quaternion.Euler(10, originYaw + yaw, 0);
            eyes.targetTexture = eyeTexture;
            eyes.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = eyeTexture;
            image.ReadPixels(new Rect(0, 0, 640, 384), 0, 0);
            image.Apply(false);
            lastFrame.SetPixels32(image.GetPixels32());
            lastFrame.Apply(false);
            RenderTexture.active = previous;
            eyes.targetTexture = null;
            return image.EncodeToJPG(87);
        }

        bool Project(JToken step, string op, out Vector3 point, out string label, out Collider surface)
        {
            point = Vector3.zero;
            label = null;
            surface = null;
            var x = (float?)step["x"];
            var y = (float?)step["y"];
            if (x == null || y == null || x < 0 || x > 1000 || y < 0 || y > 1000) return false;
            // Set the aspect explicitly because the camera is no longer attached to its texture.
            eyes.aspect = 640f / 384f;
            var target = (string)step["target"];
            var region = (string)step["region"];
            bool placeOnProp = indoor && !AtBeach && region == null && target != null && target != "person" &&
                !System.Text.RegularExpressions.Regex.IsMatch(target, @"\b(?:door|doorway|window|fireplace|archway|wall|ceiling|floor)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // The local model sometimes uses the upper-left pixel as "not found".
            if (region == null && target != null && x == 0f && y == 0f) return false;
            var rays = target == null ? new[] { Vector2.zero } : new[] {
                Vector2.zero, new Vector2(0, -.045f), new Vector2(0, -.09f),
                new Vector2(-.032f, 0), new Vector2(.032f, 0), new Vector2(0, .06f)
            };
            RaycastHit hit = default;
            foreach (var offset in rays)
            {
                var ray = eyes.ViewportPointToRay(new Vector3(x.Value / 1000 + offset.x, 1 - y.Value / 1000 + offset.y));
                if (!Physics.Raycast(ray, out var candidate, 32, ~(1 << 8), QueryTriggerInteraction.Ignore)) continue;
                var collider = candidate.collider;
                bool person = collider.transform.IsChildOf(player);
                bool prop = collider.gameObject.layer is 9 or 12;
                bool selectable = person || prop;
                // Check the photographed surface's geometry, independently of its object name.
                if (region == "floor" && (person || prop || candidate.normal.y < .7f)) continue;
                if ((region is "wall" or "corner") && (person || prop || Mathf.Abs(candidate.normal.y) > .25f)) continue;
                if (target == "person" && !person) continue;
                if (target != null && target != "person" && person) continue;
                if (placeOnProp && (collider.gameObject.layer == 10 || IsThinVerticalPartition(candidate))) continue;
                if (AtBeach && op != "look" && region == null && target != null && target != "person" && !prop) continue;
                if ((string)step["source"] == "color" && !prop) continue;
                if (op == "orbit" && !selectable) continue;
                if (op == "walk" && target == null && collider.gameObject.layer == 10) continue;
                if (region == null && target != null && collider.gameObject.name == "Floor")
                {
                    if (!(target.Contains("floor") || target.Contains("spot") || target.Contains("corner"))) continue;
                }
                hit = candidate;
                break;
            }
            if (!hit.collider) return false;
            surface = hit.collider;
            label = hit.collider.gameObject.name;
            point = region == null && hit.collider.gameObject.layer is 9 or 12 ? hit.collider.bounds.center : hit.point;
            if (hit.collider.transform.IsChildOf(player))
            {
                label = "Player";
                point = player.position + Vector3.up * .9f;
            }
            return true;
        }

        static bool IsThinVerticalPartition(RaycastHit hit)
        {
            var size = hit.collider.bounds.size;
            return Mathf.Abs(hit.normal.y) < .25f && Mathf.Min(size.x, size.z) < .13f &&
                Mathf.Max(size.x, size.z) > 1.7f && size.y > .3f;
        }

        static string TargetKey(JToken step)
        {
            var target = (string)step["target"];
            var region = (string)step["region"];
            return region == null ? target : $"{region}:{target}";
        }

        bool TryMovementRoute(JToken step, Vector3 target, Collider collider, Vector3 start, out Vector3[] route)
        {
            route = null;
            var op = (string)step["op"];
            if (op == "walk")
            {
                if (!FindStand(start, target, out var stand, (string)step["region"] == "floor")) return false;
                route = new[] { stand };
            }
            else if (op == "orbit")
            {
                var radius = collider && !collider.transform.IsChildOf(player)
                    ? Mathf.Max(1.4f, new Vector2(collider.bounds.extents.x, collider.bounds.extents.z).magnitude + .46f)
                    : 1.4f;
                return TryOrbitRoute(start, target, Mathf.Clamp((int?)step["count"] ?? 1, 1, 8),
                    (string)step["direction"] != "cw", radius, out route);
            }
            return true;
        }

        bool FindStand(Vector3 start, Vector3 target, out Vector3 stand, bool onFloor = false)
        {
            stand = default;
            if (onFloor)
            {
                // A ground target is the destination itself, not an object to stand beside.
                if (!NavMesh.SamplePosition(target, out var spot, .55f, NavMesh.AllAreas)) return false;
                var path = new NavMeshPath();
                if (!NavMesh.CalculatePath(start, spot.position, NavMesh.AllAreas, path) ||
                    path.status != NavMeshPathStatus.PathComplete) return false;
                stand = spot.position;
                return true;
            }
            var floor = new Vector3(target.x, 0, target.z);
            if (Vector3.Distance(floor, start) < .8f)
            {
                stand = start;
                return true;
            }
            var toward = Vector3.ProjectOnPlane(start - floor, Vector3.up).normalized;
            float best = float.MaxValue;
            var candidate = new NavMeshPath();
            var rings = (indoor || AtBeach) ? new[] { 1.02f, 1.38f, 1.72f, 2.06f } : new[] { 1.02f };
            foreach (float radius in rings)
            {
                for (int i = 0; i < 12; i++)
                {
                    var direction = Quaternion.Euler(0, 30 * i, 0) * toward;
                    var position = floor + direction * radius;
                    if (!NavMesh.SamplePosition(position, out var hit, .28f, NavMesh.AllAreas)) continue;
                    if (Vector3.Distance(start, hit.position) < .12f) continue;
                    if (!NavMesh.CalculatePath(start, hit.position, NavMesh.AllAreas, candidate) ||
                        candidate.status != NavMeshPathStatus.PathComplete) continue;
                    float distance = 0;
                    for (int j = 1; j < candidate.corners.Length; j++)
                        distance += Vector3.Distance(candidate.corners[j - 1], candidate.corners[j]);
                    if (distance >= best) continue;
                    best = distance;
                    stand = hit.position;
                }
                if (best < float.MaxValue) return true;
            }
            return false;
        }

        IEnumerator Move(Vector3[] stops, bool run, Vector3? orbitCentre = null, bool faceTarget = true)
        {
            stepOk = false;
            if (!nav.isOnNavMesh || !body.Live.Available) yield break;
            var points = new List<Vector3> { transform.position };
            var last = transform.position;
            float length = 0;
            foreach (var stop in stops)
            {
                if (Vector3.Distance(last, stop) < .12f) continue;
                var path = new NavMeshPath();
                if (!NavMesh.CalculatePath(last, stop, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete) yield break;
                for (int i = 1; i < path.corners.Length; i++)
                {
                    length += Vector3.Distance(points[points.Count - 1], path.corners[i]);
                    points.Add(path.corners[i]);
                }
                last = stop;
            }
            if (points.Count == 1) { stepOk = true; yield break; }
            float speed = run ? 2.35f : 1.35f;
            var deadline = Mathf.Min(Time.realtimeSinceStartup + length / speed + 12f, taskDeadline);
            status = run ? "正在跑…" : "正在移动…";
            execution.Add(new JObject { ["event"] = "path", ["meters"] = length, ["corners"] = new JArray(points.ConvertAll(p => Vec(p))), ["run"] = run });
            nav.ResetPath();
            nav.updatePosition = nav.updateRotation = false;
            if (!body.Live.Walk(points.ToArray(), speed, run)) yield break;
            var previous = transform.position;
            var start = previous;
            float first = -1;
            while (body.Live.Walking && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                var position = transform.position;
                pathLength += Vector3.Distance(previous, position);
                if (first < 0 && Vector3.Distance(start, position) > .045f)
                {
                    first = Ms(now);
                    MarkAction();
                    if (motionStart < 0) motionStart = first;
                }
                if (orbitCentre.HasValue)
                {
                    var centre = orbitCentre.Value;
                    var a = Vector3.ProjectOnPlane(previous - centre, Vector3.up);
                    var b = Vector3.ProjectOnPlane(position - centre, Vector3.up);
                    if (a.magnitude > .25f && b.magnitude > .25f) observedAngle += Vector3.SignedAngle(a, b, Vector3.up);
                }
                previous = position;
                if (nav.isOnNavMesh) nav.nextPosition = position;
            }
            stepOk = first >= 0 && !body.Live.Walking && Vector3.Distance(transform.position, last) <= .48f;
            nav.Warp(transform.position);
            nav.updatePosition = nav.updateRotation = true;
            if (stepOk && faceTarget && currentTarget.HasValue && !orbitCentre.HasValue)
                yield return Face(currentTarget.Value);
        }

        static bool TryOrbitRoute(Vector3 start, Vector3 centre, int laps, bool ccw, float radius, out Vector3[] route)
        {
            route = null;
            centre.y = 0;
            var radial = Vector3.ProjectOnPlane(start - centre, Vector3.up).normalized;
            if (radial.sqrMagnitude < .1f) radial = Vector3.back;
            const int segments = 12;
            float[] offsets = { 0, -.25f, .25f, -.5f, .5f, -.75f, .75f };
            var spokes = new List<Vector3>[segments];
            for (int i = 0; i < segments; i++)
            {
                var direction = Quaternion.Euler(0, (ccw ? -1 : 1) * i * (360f / segments), 0) * radial;
                var positions = spokes[i] = new List<Vector3>();
                foreach (float offset in offsets)
                {
                    float distance = radius + offset;
                    if (distance < .72f) continue;
                    if (NavMesh.SamplePosition(centre + direction * distance, out var spot, .18f, NavMesh.AllAreas))
                        positions.Add(spot.position);
                }
                if (positions.Count == 0) return false;
            }

            // A path between two points can take a long detour around the wrong side.
            // Connect neighbouring spokes only when the segment itself is walkable.
            var path = new NavMeshPath();
            foreach (var entry in spokes[0])
            {
                if (!NavMesh.CalculatePath(start, entry, NavMesh.AllAreas, path) ||
                    path.status != NavMeshPathStatus.PathComplete) continue;
                var links = new Dictionary<Vector3, Vector3>[segments];
                links[0] = new Dictionary<Vector3, Vector3> { { entry, entry } };
                for (int i = 1; i < segments; i++)
                {
                    links[i] = new Dictionary<Vector3, Vector3>();
                    foreach (var point in spokes[i])
                    {
                        foreach (var previous in links[i - 1].Keys)
                        {
                            if (NavMesh.Raycast(previous, point, out _, NavMesh.AllAreas)) continue;
                            links[i].TryAdd(point, previous);
                            break;
                        }
                    }
                }
                foreach (var last in links[segments - 1].Keys)
                {
                    if (NavMesh.Raycast(last, entry, out _, NavMesh.AllAreas)) continue;
                    var circuit = new Vector3[segments];
                    var point = last;
                    for (int i = segments - 1; i >= 0; i--)
                    {
                        circuit[i] = point;
                        point = links[i][point];
                    }
                    route = new Vector3[laps * segments + 1];
                    for (int i = 0; i < route.Length; i++) route[i] = circuit[i % segments];
                    return true;
                }
            }
            return false;
        }

        IEnumerator Orbit(Vector3[] route, Vector3 centre, int laps, bool ccw, bool run)
        {
            // Exclude the approach from the measured circuit.
            yield return Move(new[] { route[0] }, run, faceTarget: false);
            if (!stepOk) yield break;
            float before = observedAngle;
            yield return Move(route, run, centre);
            var measured = (observedAngle - before) / 360f;
            stepOk &= Mathf.Abs(measured - laps * (ccw ? -1 : 1)) <= .18f;
            execution.Add(new JObject { ["event"] = "circuits", ["requested"] = laps, ["measured"] = measured });
        }

        IEnumerator Face(Vector3 target)
        {
            var heading = Vector3.ProjectOnPlane(target - transform.position, Vector3.up);
            if (heading.sqrMagnitude < .01f) yield break;
            var rotation = Quaternion.LookRotation(heading);
            body.LookAt(target);
            var start = transform.rotation;
            for (float t = 0; t < .42f; t += Time.unscaledDeltaTime)
            {
                transform.rotation = Quaternion.Slerp(start, rotation, t / .42f);
                if (Quaternion.Angle(start, transform.rotation) > 3f) MarkAction();
                yield return null;
            }
            transform.rotation = rotation;
            MarkAction();
        }

        IEnumerator Gesture(string name, float seconds, JObject row, bool photoAfter, bool described = false)
        {
            stepOk = false;
            if (string.IsNullOrWhiteSpace(name) || (!described && !Allowed.Contains(name)) || !body.Live.Available) yield break;
            status = described ? "ARDY 正在生成描述的动作…" : $"ARDY 生成动作 · {name}";
            int startedSerial = body.Live.VisualLabFrameSerial;
            string prompt = name;
            if (described)
            {
                using var hasher = SHA256.Create();
                prompt = "text_" + BitConverter.ToString(hasher.ComputeHash(Encoding.UTF8.GetBytes(name)))
                    .Replace("-", "").ToLowerInvariant();
                if (!body.Live.PlayText(name, seconds)) yield break;
            }
            else if (!body.Live.Play(name, seconds)) yield break;
            var deadline = Time.realtimeSinceStartup + (described ? 12f : 5f);
            while (Time.realtimeSinceStartup < deadline)
            {
                if (body.Live.Prompt == prompt && body.Live.VisualLabFrameSerial > startedSerial && body.Live.Weight > .4f)
                {
                    MarkAction();
                    if (motionStart < 0) motionStart = Ms(now);
                    row["first_motion_ms"] = Ms(now);
                    break;
                }
                yield return null;
            }
            if (row["first_motion_ms"] == null) yield break;
            float until = Time.realtimeSinceStartup + seconds;
            var animator = body.GetComponent<Animator>();
            var handL = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            var handR = animator.GetBoneTransform(HumanBodyBones.RightHand);
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            var footL = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            var footR = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            float leftFootRise = 0, rightFootRise = 0, rightFootReachAtPeak = 0;
            float maxLeftRelative = float.MinValue, maxRightRelative = float.MinValue;
            float minHips = float.MaxValue, maxL = float.MinValue, maxR = float.MinValue;
            int frameAtStart = body.Live.VisualLabFrameSerial;
            while (Time.realtimeSinceStartup < until)
            {
                if (photoAfter && row["photo_ms"] == null && Time.realtimeSinceStartup > until - seconds * .45f)
                {
                    TakePhoto();
                    row["photo_ms"] = Ms(now);
                }
                minHips = Mathf.Min(minHips, hips.position.y);
                maxL = Mathf.Max(maxL, handL.position.y);
                maxR = Mathf.Max(maxR, handR.position.y);
                maxLeftRelative = Mathf.Max(maxLeftRelative, handL.position.y - head.position.y);
                maxRightRelative = Mathf.Max(maxRightRelative, handR.position.y - head.position.y);
                leftFootRise = Mathf.Max(leftFootRise, footL.position.y - footR.position.y);
                float rightRise = footR.position.y - footL.position.y;
                if (rightRise > rightFootRise)
                {
                    rightFootRise = rightRise;
                    rightFootReachAtPeak = Vector3.Dot(footR.position - hips.position, transform.forward);
                }
                yield return null;
            }
            row["min_hips_y"] = minHips;
            row["generated_frames_played"] = body.Live.VisualLabFrameSerial - frameAtStart;
            row["max_left_hand_y"] = maxL;
            row["max_right_hand_y"] = maxR;
            row["max_left_hand_above_head_m"] = maxLeftRelative;
            row["max_right_hand_above_head_m"] = maxRightRelative;
            row["left_foot_rise_m"] = leftFootRise;
            row["right_foot_rise_m"] = rightFootRise;
            row["right_foot_forward_at_peak_m"] = rightFootReachAtPeak;
            stepOk = body.Live.Available;
        }

        bool TakePhoto()
        {
            var rotation = observer.transform.rotation;
            var position = observer.transform.position;
            var centre = (transform.position + player.position) * .5f + Vector3.up * .92f;
            var side = Vector3.Cross(Vector3.up, player.position - transform.position).normalized;
            if (side.sqrMagnitude < .1f) side = Vector3.back;
            Vector3? clear = null;
            foreach (var angle in new[] { 0f, 180f, 30f, -30f, 150f, 210f, 60f, -60f })
            {
                var candidate = centre + Quaternion.Euler(0, angle, 0) * side * 3.5f + Vector3.up * .55f;
                var eyeLevel = Vector3.up * 1.05f;
                const int walls = (1 << 10) | (1 << 12);
                if (!Physics.Raycast(candidate, Vector3.down, 3f, walls) ||
                    Physics.Linecast(candidate, transform.position + eyeLevel, walls) ||
                    Physics.Linecast(candidate, player.position + eyeLevel, walls)) continue;
                clear = candidate;
                break;
            }
            if (!clear.HasValue) return false;
            photoSerial++;
            latestPhoto = Path.Combine(directory, $"{taskId}-photo-{photoSerial}.png");
            observer.transform.position = clear.Value;
            observer.transform.LookAt(centre);
            var texture = new RenderTexture(960, 600, 24);
            var photo = new Texture2D(960, 600, TextureFormat.RGB24, false);
            var prior = RenderTexture.active;
            observer.targetTexture = texture;
            observer.Render();
            RenderTexture.active = texture;
            photo.ReadPixels(new Rect(0, 0, 960, 600), 0, 0);
            photo.Apply();
            File.WriteAllBytes(latestPhoto, photo.EncodeToPNG());
            observer.targetTexture = null;
            observer.transform.SetPositionAndRotation(position, rotation);
            RenderTexture.active = prior;
            Destroy(texture);
            Destroy(photo);
            return true;
        }

        void MarkAction()
        {
            if (firstAction >= 0) return;
            firstAction = Ms(now);
            if (testMode) File.WriteAllText(Path.Combine(directory, taskId + ".moving"), "");
        }

        static float Ms(float from) => Mathf.Round((Time.realtimeSinceStartup - from) * 1000);
        static JArray Vec(Vector3 v) => new JArray(v.x, v.y, v.z);

        void Finish(string verdict, string message)
        {
            status = message;
            active = null;
            frameTimes.Sort();
            float p95 = frameTimes.Count == 0 ? 0 : frameTimes[Mathf.FloorToInt((frameTimes.Count - 1) * .95f)];
            var result = new JObject
            {
                ["id"] = taskId, ["command"] = taskText,
                ["result"] = verdict, ["message"] = message, ["first_action_ms"] = firstAction,
                ["first_ardy_motion_ms"] = motionStart, ["total_ms"] = Ms(now),
                ["p95_frame_ms"] = p95, ["samples"] = frameTimes.Count,
                ["distance_m"] = pathLength, ["orbit_degrees"] = observedAngle,
                ["position"] = Vec(transform.position), ["yaw"] = transform.eulerAngles.y,
                ["red"] = red ? Vec(red.position) : null, ["blue"] = blue ? Vec(blue.position) : null, ["player"] = Vec(player.position),
                ["photo"] = latestPhoto, ["last_view"] = proof, ["events"] = new JArray(execution),
            };
            var file = Path.Combine(directory, taskId + ".json");
            File.WriteAllText(file + ".tmp", result.ToString(Formatting.Indented));
            if (File.Exists(file)) File.Replace(file + ".tmp", file, null);
            else File.Move(file + ".tmp", file);
            Debug.Log($"[VisualLab] {taskId} {verdict} first={firstAction}ms p95frame={p95:0.0}ms");
            speech?.NotifyResult(verdict, message);
        }
    }
}
