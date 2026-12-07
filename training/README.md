# ModularBlazor.Ai.Training

The operator's tool for Module.Ai's opt-in fine-tuning (phase A6). It is **not** part of the module: the host never loads it,
and the module never starts it. The contract it follows is [docs/training-interface.md](../docs/training-interface.md).

```
training/
  Ai.Training/   the .NET command line: talks to /api/ai/training, prepares the examples, runs the script, registers, reports
  qlora/         train_qlora.py (Unsloth QLoRA) and its requirements
```

## Rules it keeps

- **Only with consent, only off-hours, only when asked.** `train` is a dry run unless `--run` is given, and then it refuses while
  the tenant's consent is `none` or the module says the window (`Ai:Training:Window`) is closed. `--ignore-window` exists for a
  second machine that does not serve; never use it on the serving GPU. Pausing the serving Ollama on that GPU is the operator's job.
- **Exactly the exported data.** `prepare` checks the pairs against the manifest's SHA-256 and writes nothing on a mismatch;
  `register` sends the same hash, and the module refuses an adapter trained on other data.
- **No secrets, no text in logs.** The token is read from `AI_TRAINING_TOKEN` and only goes into the Authorization header; the
  tool and the script print counts, never examples.
- **Tenant data stays in the work folder.** `training/work/` is git-ignored. Delete a tenant's work folder when the run is done.
- **It cannot make an adapter serve.** Promotion, the rollout and rollback are the tenant admin's (`ai.configure`).

## A run, step by step

Set the API and the tenant once per shell (the token belongs to the tenant's `ai.train` account):

```powershell
$env:AI_TRAINING_TOKEN = '<token>'
$t = 'dotnet run --project training/Ai.Training --'
```

1. `status`: is the window open, what is the consent, how many pairs are eligible.
   `dotnet run --project training/Ai.Training -- status --api https://gateway --tenant acme`
2. The admin makes a dataset (`POST /api/ai/training/datasets`); note its id.
3. `prepare --dataset 7 --out training/work/acme-v7 --api ... --tenant acme`: `train.jsonl`, built with the module's own SEO
   prompt (`SeoPrompt`, without few-shot examples) and the starter `seo` group schema (`--schema file.json` for another group), plus
   `manifest.json` and `work.json`. A pair's user message uses the post's whole title and texts when the dataset carries them
   (format 2), else the 600-character summary.
4. Python environment, once: `python -m venv training/qlora/.venv`, then
   `training/qlora/.venv/Scripts/pip install -r training/qlora/requirements.txt` (CUDA GPU).
5. `train --work training/work/acme-v7 --hf-model unsloth/Qwen3-4B --python training/qlora/.venv/Scripts/python --api ... --tenant acme`
   prints the command (dry run). Add `--run` inside the window to train. `--export gguf` (default) writes a merged, quantized GGUF;
   `--export adapter` a LoRA folder (Ollama reads adapters of some architectures only).
6. `publish --work training/work/acme-v7 --base-model qwen3:4b --serving-name qwen3-4b-seo-acme-v7` writes the Modelfile (for a GGUF:
   the base model's own Modelfile with its FROM line replaced, so the chat template carries over). Add `--run` to `ollama create`
   it in the Ollama that serves the tenant. Nobody is served by it yet.
7. `register --work training/work/acme-v7 --base-model qwen3:4b --serving-name qwen3-4b-seo-acme-v7 --api ... --tenant acme`: a
   candidate; the answer has its id.
8. Evaluate both models on the fixed set and report:
   ```
   dotnet run -c Release --project eval/Ai.Eval -- --model qwen3:4b --report training/work/acme-v7/baseline.json --role baseline
   dotnet run -c Release --project eval/Ai.Eval -- --model qwen3-4b-seo-acme-v7 --report training/work/acme-v7/candidate.json --role candidate
   ```
   then `report --adapter 3 --file .../baseline.json` and `report --adapter 3 --file .../candidate.json`, and `gate --adapter 3`.
9. The admin promotes (10 % first), widens the rollout, or rolls back.

## A shared adapter

For tenants whose consent is `contribute` (and only them). Set one token per tenant, `AI_TRAINING_TOKEN_<TENANT>` (upper case,
other characters as `_`: `acme-news` → `AI_TRAINING_TOKEN_ACME_NEWS`); the shared commands take no `--tenant`.

1. `prepare-shared --tenants acme,globex --capability seo --out training/work/shared-seo --api ...`: refuses a tenant that does
   not contribute or has no contribute dataset; checks each hash; writes one `train.jsonl` and `sources.json` (tenant, dataset,
   version, hash per source; it stays in the git-ignored work folder).
2. `train --work training/work/shared-seo ...` as above: with `--run` it also checks every source still contributes.
3. `publish`, then `register-shared --work training/work/shared-seo --base-model qwen3:4b --api ...`: registers the candidate in
   every source tenant (serving name `qwen3-4b-seo-shared-<8 hex>` unless `--serving-name`), naming the sources by hash only.
4. Evaluate and `report` in each tenant (each has its own adapter id); each tenant's admin promotes on its own.
5. `sync-shared --work training/work/shared-seo --api ...`, regularly: when a source stopped contributing or its dataset is gone,
   it reports the withdrawal to the other tenants (their shared adapters stop serving after `Ai:Training:SharedWithdrawalDays`)
   and exits with 3. Prepare again without that tenant and promote the new version before the deadline.

## Sizes

QLoRA on a 4B model needs about 6–8 GB of GPU memory with short contexts; an 8B model fits 16–24 GB; 14B is tight even on 24 GB.
Each tenant adapter is one more model load in Ollama, so adapters are for a few large tenants.

## Not tried

The tool's network and file steps are unit-tested only through their pure parts (hash check, examples, run guard, Modelfile,
the shared steps: token names, the newest contribute dataset, withdrawn sources, the shared serving name). The shared commands
have not been run against a server.
No training has run: not on the serving GPU, not anywhere. The Python script was only checked to parse and print its help.
