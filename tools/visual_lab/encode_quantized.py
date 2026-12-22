"""Encode ARDY motion descriptions using quantized local LLM2Vec."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import time

import numpy as np
import torch
from peft import PeftModel
from transformers import AutoConfig, AutoTokenizer, BitsAndBytesConfig
from ardy.model.llm2vec.llm2vec import LLM2Vec
from ardy.model.llm2vec.models.bidirectional_llama import LlamaBiModel


class QuantizedEncoder:
    def __init__(self, root, device='cuda:0', offload=False):
        root = Path(root)
        self.device = torch.device(device)
        self.offload = offload and self.device.type == 'cuda'
        load_device = 'cpu' if self.offload else device
        print('Loading bidirectional Llama 3 encoder', flush=True)
        config = AutoConfig.from_pretrained(root / 'base', local_files_only=True)
        config.is_causal = False
        config.use_cache = False
        quantization = BitsAndBytesConfig(load_in_4bit=True, bnb_4bit_compute_dtype=torch.bfloat16,
                                         bnb_4bit_quant_type='nf4', bnb_4bit_use_double_quant=True)
        base = LlamaBiModel.from_pretrained(root / 'base', config=config, device_map={'': load_device},
                                          local_files_only=True, quantization_config=quantization,
                                          dtype=torch.bfloat16, attn_implementation='eager')
        # The vocabulary table is about 1 GiB. Only copy the requested rows to the GPU.
        self.token_embeddings = base.get_input_embeddings().to('cpu')
        base.set_input_embeddings(torch.nn.Identity())
        enc = PeftModel.from_pretrained(base, root / 'mntp', adapter_name='mntp', local_files_only=True)
        enc.load_adapter(root / 'supervised', adapter_name='supervised', local_files_only=True)
        # Concatenate the two LoRA deltas without requantizing the base weights.
        enc.add_weighted_adapter(['mntp', 'supervised'], [1., 1.], 'llm2vec', combination_type='cat')
        enc.set_adapter('llm2vec')
        enc.delete_adapter('mntp')
        enc.delete_adapter('supervised')
        enc.eval()
        enc.config._name_or_path = 'meta-llama/Meta-Llama-3-8B-Instruct'
        tokenizer = AutoTokenizer.from_pretrained(root / 'base', local_files_only=True)
        tokenizer.pad_token = tokenizer.eos_token
        tokenizer.padding_side = 'left'
        self.model = LLM2Vec(model=enc, tokenizer=tokenizer)
        if self.offload:
            # Keep half the transformer resident. Move the other half only when a new caption arrives.
            split = len(base.layers) // 2
            self.standby_layers = tuple(base.layers[split:])
            for i, layer in enumerate(base.layers):
                if i < split:
                    layer.to(self.device, non_blocking=True)
            base.norm.to(self.device)
            base.rotary_emb.to(self.device)
        if self.device.type == 'cuda':
            torch.cuda.empty_cache()

    @torch.inference_mode()
    def encode(self, text):
        prepared = self.model.prepare_for_tokenization(self.model._convert_to_str('', text))
        batch = self.model.tokenize([prepared])
        batch['inputs_embeds'] = self.token_embeddings(batch.pop('input_ids'))
        batch = {key: value.to(self.device) for key, value in batch.items()}
        if self.offload:
            try:
                for layer in self.standby_layers:
                    layer.to(self.device, non_blocking=True)
                embedding = self.model.forward(batch).reshape(1, 4096).float()
            finally:
                for layer in self.standby_layers:
                    layer.to('cpu', non_blocking=True)
                torch.cuda.synchronize(self.device)
                torch.cuda.empty_cache()
        else:
            embedding = self.model.forward(batch).reshape(1, 4096).float()
        if not torch.isfinite(embedding).all() or torch.linalg.vector_norm(embedding) == 0:
            raise ValueError('Invalid text embedding')
        return embedding


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--encoder', type=Path, required=True)
    parser.add_argument('--prompts', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    prompts = json.loads(args.prompts.read_text(encoding='utf-8'))
    features = {}
    if args.out.exists():
        with np.load(args.out) as cache:
            features = dict(cache)
    pending = []
    for name, value in prompts.items():
        key = hashlib.sha1(value.encode('utf-8')).hexdigest()
        if key not in features:
            pending.append((name, value, key))
    if not pending:
        print('All prompts cached', flush=True)
        return
    encoder = QuantizedEncoder(args.encoder)
    for name, value, key in pending:
        start = time.monotonic()
        features[key] = encoder.encode(value).cpu().numpy()
        temporary = args.out.with_suffix('.tmp.npz')
        np.savez(temporary, **features)
        os.replace(temporary, args.out)
        print(f'{name}: {time.monotonic() - start:.2f}s', flush=True)
    print(f'{len(features)} prompts cached', flush=True)


if __name__ == '__main__':
    main()
