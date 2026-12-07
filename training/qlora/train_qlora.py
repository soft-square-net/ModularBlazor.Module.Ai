"""QLoRA fine-tuning of one tenant's adapter for Module.Ai (phase A6), run by ModularBlazor.Ai.Training.

Reads train.jsonl ({"messages": [system, user, assistant]} per line, built with the module's own SEO prompt), trains a
4-bit LoRA adapter with Unsloth, and exports either a merged, quantized GGUF (default: Ollama serves it for any
architecture) or the LoRA adapter folder (Ollama's ADAPTER reads some architectures only).

It never contacts the platform, logs no example text, and writes only under --out. It is started by the tool only with
--run, inside the off-hours window, while serving is paused on that GPU (the operator's job).

    python train_qlora.py --data work/train.jsonl --model unsloth/Qwen3-4B --out work/out [--export gguf|adapter]
"""

import argparse
import json
import os
import sys


def parse():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--data", required=True, help="train.jsonl from `ModularBlazor.Ai.Training prepare`")
    p.add_argument("--model", required=True, help="the Hugging Face id of the base model the tenant is served now")
    p.add_argument("--out", required=True)
    p.add_argument("--export", choices=["gguf", "adapter"], default="gguf")
    p.add_argument("--quant", default="q4_k_m", help="GGUF quantization (gguf export)")
    p.add_argument("--epochs", type=float, default=2.0)
    p.add_argument("--rank", type=int, default=16)
    p.add_argument("--lr", type=float, default=2e-4)
    p.add_argument("--max-seq", type=int, default=4096)
    p.add_argument("--batch", type=int, default=2)
    p.add_argument("--accumulate", type=int, default=4)
    p.add_argument("--eval-share", type=float, default=0.05, help="held-out share for the training loss check")
    p.add_argument("--seed", type=int, default=3407)
    return p.parse_args()


def main():
    a = parse()
    with open(a.data, encoding="utf-8") as f:
        rows = [json.loads(line) for line in f if line.strip()]
    if not rows:
        sys.exit("train.jsonl is empty")
    for i, row in enumerate(rows):
        roles = [m.get("role") for m in row.get("messages", [])]
        if roles != ["system", "user", "assistant"]:
            sys.exit(f"line {i + 1}: expected system, user, assistant messages")

    # Imported here so --help works without a GPU stack.
    from unsloth import FastLanguageModel
    from unsloth.chat_templates import train_on_responses_only
    from datasets import Dataset
    from trl import SFTConfig, SFTTrainer

    model, tokenizer = FastLanguageModel.from_pretrained(model_name=a.model, max_seq_length=a.max_seq, load_in_4bit=True)
    model = FastLanguageModel.get_peft_model(
        model, r=a.rank, lora_alpha=a.rank, lora_dropout=0.0, bias="none",
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"],
        use_gradient_checkpointing="unsloth", random_state=a.seed)

    texts = [tokenizer.apply_chat_template(r["messages"], tokenize=False) for r in rows]
    data = Dataset.from_dict({"text": texts}).train_test_split(test_size=a.eval_share, seed=a.seed) if len(texts) >= 40 else None
    train = data["train"] if data else Dataset.from_dict({"text": texts})

    trainer = SFTTrainer(
        model=model, tokenizer=tokenizer, train_dataset=train, eval_dataset=data["test"] if data else None,
        args=SFTConfig(
            dataset_text_field="text", max_seq_length=a.max_seq, per_device_train_batch_size=a.batch,
            gradient_accumulation_steps=a.accumulate, num_train_epochs=a.epochs, learning_rate=a.lr,
            lr_scheduler_type="cosine", warmup_ratio=0.03, logging_steps=10, optim="adamw_8bit", seed=a.seed,
            output_dir=os.path.join(a.out, "checkpoints"), report_to="none", save_strategy="no",
            eval_strategy="epoch" if data else "no"))

    # Learn the answers only (the values the editor kept), not the prompt.
    template = tokenizer.chat_template or ""
    if "<|im_start|>" in template:
        trainer = train_on_responses_only(trainer, instruction_part="<|im_start|>user\n", response_part="<|im_start|>assistant\n")

    stats = trainer.train()
    os.makedirs(a.out, exist_ok=True)
    if a.export == "adapter":
        model.save_pretrained(os.path.join(a.out, "adapter"))
        tokenizer.save_pretrained(os.path.join(a.out, "adapter"))
    else:
        model.save_pretrained_gguf(os.path.join(a.out, "gguf"), tokenizer, quantization_method=a.quant)
        # Unsloth writes the file under the folder; the tool looks for *.gguf directly under --out.
        for root, _, files in os.walk(os.path.join(a.out, "gguf")):
            for name in files:
                if name.endswith(".gguf"):
                    os.replace(os.path.join(root, name), os.path.join(a.out, name))

    with open(os.path.join(a.out, "train-summary.json"), "w", encoding="utf-8") as f:
        json.dump({"examples": len(rows), "model": a.model, "export": a.export, "epochs": a.epochs, "rank": a.rank,
                   "trainLoss": getattr(stats, "training_loss", None)}, f, indent=2)
    print(f"done: {len(rows)} examples, loss {getattr(stats, 'training_loss', None)}")


if __name__ == "__main__":
    main()
