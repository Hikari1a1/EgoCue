# Third-party software and model terms

The repository's [Apache-2.0 license](LICENSE) covers EgoCue source code and included project assets. The Unity Editor, external packages, model weights, datasets, avatars, and voice files are obtained separately and remain subject to their respective terms.

## Software dependencies

- **NVIDIA ARDY.** The framework is licensed under Apache-2.0. Its attribution file lists LLM2Vec and other components distributed with the framework. [ARDY license](https://github.com/nv-tlabs/ardy/blob/e706e27acc88070918308a10922b8f7174d0825e/LICENSE) · [ARDY attributions](https://github.com/nv-tlabs/ardy/blob/e706e27acc88070918308a10922b8f7174d0825e/ATTRIBUTIONS.MD)
- **llama.cpp.** [MIT license](https://github.com/ggml-org/llama.cpp/blob/master/LICENSE)
- **UniVRM and UniGLTF.** [UniVRM v0.131.4 license and copyright notices](https://github.com/vrm-c/UniVRM/blob/v0.131.4/LICENSE.txt)
- **Unity Editor and built-in modules.** [Unity Editor Software Terms](https://unity.com/legal/editor-terms-of-service)
- **Unity Package Manager dependencies.** AI Navigation, Input System, URP, uGUI, Cinemachine, Animation Rigging, and Unity's Newtonsoft JSON wrapper use the Unity Companion License. For editor integrations and other packages, consult the license and notices in the installed packages. [Unity Companion License](https://unity.com/legal/licenses/unity_companion_license) · [Manifest](Packages/manifest.json) · [Lockfile](Packages/packages-lock.json)
- **PyTorch, NumPy, and SciPy.** CUDA builds also include components subject to the notices in their distribution packages. [PyTorch license](https://github.com/pytorch/pytorch/blob/main/LICENSE) · [NumPy license](https://github.com/numpy/numpy/blob/main/LICENSE.txt) · [SciPy license](https://github.com/scipy/scipy/blob/main/LICENSE.txt)
- **Transformers, PEFT, bitsandbytes, and Hugging Face Hub.** [Transformers license](https://github.com/huggingface/transformers/blob/main/LICENSE) · [PEFT license](https://github.com/huggingface/peft/blob/main/LICENSE) · [bitsandbytes license](https://github.com/bitsandbytes-foundation/bitsandbytes/blob/main/LICENSE) · [Hugging Face Hub license](https://github.com/huggingface/huggingface_hub/blob/main/LICENSE)
- **Pillow and websockets.** [Pillow license](https://github.com/python-pillow/Pillow/blob/main/LICENSE) · [websockets license](https://github.com/python-websockets/websockets/blob/main/LICENSE)

## Model downloads

- **Qwen3-VL 2B Instruct Q4 GGUF.** The Unsloth conversion lists Apache-2.0. [Unsloth conversion](https://huggingface.co/unsloth/Qwen3-VL-2B-Instruct-GGUF) · [Original Qwen model](https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct)
- **Qwen3-VL Q8 visual projector.** The ggml-org conversion page names the Apache-2.0 Qwen model as its source and has no separate license field for the converted files. [ggml-org conversion](https://huggingface.co/ggml-org/Qwen3-VL-2B-Instruct-GGUF) · [Original Qwen model](https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct)
- **ARDY SOMA 30 FPS checkpoint.** The weights use the NVIDIA Open Model Agreement. [Model card](https://huggingface.co/nvidia/ARDY-SOMA-RP-30FPS-Horizon60) · [NVIDIA Open Model Agreement](https://www.nvidia.com/en-us/agreements/enterprise-software/nvidia-open-model-agreement/)
- **Llama 3 8B Instruct 4-bit.** The Unsloth quantization uses the Meta Llama 3 Community License. [Unsloth quantization](https://huggingface.co/unsloth/llama-3-8b-Instruct-bnb-4bit) · [Meta Llama 3 Community License](https://huggingface.co/unsloth/llama-3-8b-Instruct-bnb-4bit/blob/main/LICENSE) · [Acceptable Use Policy](https://llama.meta.com/llama3/use-policy)
- **LLM2Vec MNTP and supervised adapters.** Both model cards list MIT. The underlying Llama 3 weights remain subject to the Meta license. [MNTP adapter](https://huggingface.co/McGill-NLP/LLM2Vec-Meta-Llama-3-8B-Instruct-mntp) · [Supervised adapter](https://huggingface.co/McGill-NLP/LLM2Vec-Meta-Llama-3-8B-Instruct-mntp-supervised)

**Built with Meta Llama 3** for the ARDY text encoder documented in the README.

Meta Llama 3 is licensed under the Meta Llama 3 Community License, Copyright © Meta Platforms, Inc. All Rights Reserved.

For a separate build that bundles a Unity player, avatar, model weights, or voice assets, review their redistribution terms and include the notices required for the files you ship.