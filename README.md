# EgoCue

First-person scene understanding and natural-language avatar control in Unity.

Give a VRM character an instruction such as **“Walk to the red crate, then wave.”** EgoCue uses the character's camera to find the target, checks that Unity can reach it, and plays the resulting motion on the avatar. The project includes a small Unity demo scene that you can generate after importing your own VRM 1.0 avatar.

## How it works

1. **Interpret and locate.** Qwen3-VL parses the instruction into ordered actions. When an action needs a target, the planner searches camera views and checks whether each proposed point matches the requested object.
2. **Plan in Unity.** Unity projects the point from the corresponding view into the scene. For movement, it checks for a reachable destination and route on the NavMesh before accepting the target.
3. **Generate and retarget.** ARDY generates motion on a SOMA skeleton. Unity retargets the motion to the VRM avatar's humanoid bones.

**Built with Meta Llama 3** for the ARDY text encoder.

## Quick start

The commands below are for Windows PowerShell. You need **Unity 6000.6.0f1**, Git, Python **3.10 or 3.11**, a VRM **1.0** avatar, and an NVIDIA GPU with a driver compatible with the CUDA build of PyTorch. Install Windows Build Support if you want to build a standalone player.

### 1. Open the Unity project

1. Open the repository root in Unity Hub and let Package Manager resolve the dependencies.
2. Copy your avatar to `Assets/LocalAvatar/model.vrm`, creating the directory if needed.
3. Select **Visual Lab → Create demo scene**. Unity opens the generated scene at `Assets/Scenes/VisualLab.unity`.

### 2. Install the local services and download the models

Run the commands from the repository root. This example uses PyTorch with CUDA 12.8. ARDY's optional C++ MotionCorrection extension is disabled for this setup.

```powershell
python -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install --upgrade pip
python -m pip install torch --index-url https://download.pytorch.org/whl/cu128

New-Item -ItemType Directory -Force dependencies | Out-Null
git clone https://github.com/nv-tlabs/ardy.git dependencies/ardy
git -C dependencies/ardy checkout e706e27acc88070918308a10922b8f7174d0825e
$env:ARDY_SKIP_MOTION_CORRECTION = '1'
python -m pip install -e dependencies/ardy
python -m pip install "bitsandbytes==0.50.2" "websockets==16.1.1" Pillow
```

Review the [model terms](THIRD_PARTY.md#model-downloads) before downloading. If Hugging Face prompts for authentication, complete the model's access requirements and run `hf auth login`.

```powershell
hf download unsloth/Qwen3-VL-2B-Instruct-GGUF Qwen3-VL-2B-Instruct-Q4_K_M.gguf --local-dir models/qwen
hf download ggml-org/Qwen3-VL-2B-Instruct-GGUF mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf --local-dir models/qwen
hf download nvidia/ARDY-SOMA-RP-30FPS-Horizon60 --local-dir models/soma/ARDY-SOMA-RP-30FPS-Horizon60
hf download unsloth/llama-3-8b-Instruct-bnb-4bit --local-dir models/llm2vec/base
hf download McGill-NLP/LLM2Vec-Meta-Llama-3-8B-Instruct-mntp --local-dir models/llm2vec/mntp
hf download McGill-NLP/LLM2Vec-Meta-Llama-3-8B-Instruct-mntp-supervised --local-dir models/llm2vec/supervised

python tools/visual_lab/encode_quantized.py --encoder models/llm2vec --prompts tools/ardy/prompts.json --out models/prompts.npz
```

### 3. Start the services

Install a vision-capable build from [llama.cpp Releases](https://github.com/ggml-org/llama.cpp/releases) and put `llama-server` on your PATH. Start each service in a separate PowerShell window from the repository root.

**Qwen3-VL on port 8840**

```powershell
llama-server --host 127.0.0.1 --port 8840 -m models/qwen/Qwen3-VL-2B-Instruct-Q4_K_M.gguf --mmproj models/qwen/mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf -ngl 99 -c 4096 -np 1 --image-min-tokens 1024
```

**Vision planner on port 8843**

```powershell
.\.venv\Scripts\Activate.ps1
python tools/visual_lab/planner.py --port 8843 --warm-vision
```

**ARDY motion server on port 8791**

```powershell
.\.venv\Scripts\Activate.ps1
$env:PYTHONPATH = (Resolve-Path 'tools/visual_lab').Path
$env:ARDY_SKIP_MOTION_CORRECTION = '1'
python tools/ardy/ardy_server.py --checkpoints models/soma --text-cache models/prompts.npz --text-encoder models/llm2vec --text-device cuda --steps 5
```

### 4. Run the demo

Check the planner with `Invoke-RestMethod http://127.0.0.1:8843/ready` and wait for the ARDY terminal to print `ready on port 8791`. Press **Play** in Unity. Press **E** to enter an instruction and **Esc** to return to the scene.

Try **“Wave,” “Turn around,”** and **“Walk to the red crate, then wave.”** To check how the system handles missing targets, ask it to walk to a purple piano. The demo has no piano.

If the first custom motion times out, wait for `text encoded` in the ARDY terminal and retry the instruction. Preset motions use the prompt cache generated during setup. If the services compete for GPU memory, reduce the layer count passed to llama.cpp with `-ngl`, or try `--text-device cpu` for the ARDY text encoder.

### Standalone Windows build

Close the Unity Editor and run the following from the repository root. Replace the executable path with your Unity installation. Start the same local services before launching `Build/VisualLab.exe`.

```powershell
& '<path-to-Unity.exe>' -batchmode -nographics -quit -projectPath (Get-Location).Path -executeMethod AiWorld.EditorTools.VisualLabBuilder.BuildPlayer
```

## Optional text-to-speech

The demo runs with speech disabled by default. To integrate a provider, set `OptionalSpeech.endpoint` and call `OptionalSpeech.Speak(text)` from your dialogue code. The endpoint receives an HTTP POST with JSON such as `{"text":"Hello"}` and returns `audio/wav`. Enable **Read Result Messages** on the scene's avatar root to try the adapter with action results. Speech runs asynchronously and the action pipeline does not wait for audio.

## Runtime data

With the default configuration, scene images and instructions go to the local planner. The planner calls Qwen locally, and Unity sends motion requests to ARDY over a local WebSocket.

Unity saves instructions, scene captures, generated photos, and execution diagnostics under `Application.persistentDataPath/VisualLab`. Use `-labData` to choose a different directory. Remove that directory to clear the local records. If you configure a remote vision or speech endpoint, it receives the associated images, instructions, or text. Keep local recordings, avatars, weights, and credentials out of issues and contributions.

## Source layout

- [Vision planner](tools/visual_lab/planner.py) handles instruction parsing, target localization, and visual verification.
- [Unity controller](Assets/Scripts/VisualLab.cs) handles camera search, ray projection, NavMesh routing, and action execution.
- [Motion server](tools/ardy/ardy_server.py) and [motion plans](tools/ardy/plans.py) handle route constraints and stream ARDY motion.
- [LiveMotion](Assets/Scripts/Agents/LiveMotion.cs) and [AvatarRig](Assets/Scripts/Agents/AvatarRig.cs) retarget SOMA motion and apply pose corrections.
- [Demo builder](Assets/Scripts/Editor/VisualLabBuilder.cs) generates the Unity test scene.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for issue reports, pull requests, project checks, and release preparation.

## License

EgoCue is released under [Apache-2.0](LICENSE). See [NOTICE](NOTICE) for attribution and [THIRD_PARTY.md](THIRD_PARTY.md) for dependency and model terms.