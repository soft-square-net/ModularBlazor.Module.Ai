# The training interface (A6)

Module.Ai never trains a model. A separate tool, `ModularBlazor.Ai.Training` ([training/](../training/README.md) in this repo;
QLoRA, run by the operator in the off-hours window on the serving GPU or on another machine), does. This page is the contract between the two: **a dataset manifest
in, an adapter and eval reports out.** Everything goes over the module's HTTP API under `/api/ai/training`, as one tenant
(the usual tenant header and a bearer token).

## Who holds which permission

| Permission | Holder | Routes |
| --- | --- | --- |
| `ai.train` | the trainer's service account | `GET status`, `GET datasets`, `GET datasets/{id}/manifest`, `GET datasets/{id}/data`, `POST adapters`, `GET adapters`, `POST adapters/{id}/eval`, `GET adapters/{id}/gate`, `POST shared/withdrawals` |
| `ai.configure` | the tenant's AI admin | `POST datasets`, `DELETE datasets/{id}`, `POST adapters/{id}/promote`, `POST adapters/{id}/rollout`, `POST rollback/{capability}`; it also reads `GET status`, `GET datasets`, `GET datasets/{id}/manifest`, `GET adapters` and `GET adapters/{id}/gate` (the training page, `/ai/training`), never the pairs |

The trainer can prepare a candidate and report its scores; only the tenant's admin can make it serve, and only through the gate.

## The steps

1. **Window.** `GET /training/status` returns `window` (`Ai:Training:Window`, UTC, e.g. `01:00-05:00`), `windowOpen`, the tenant's
   `consent` and, per capability that can be tuned (`Ai:Training:Capabilities`, `seo` today), the eligible pairs, `minPairs`, the
   dataset count and the active adapter. The trainer starts only while `windowOpen` is true and the consent is not `none`.
   Module.Ai does not pause serving: the trainer (or the operator) stops the Ollama serving and starts it again afterwards.
2. **Dataset.** The admin makes one: `POST /training/datasets { capability, level?, cultures?, postKind?, from?, to?, dispositions?, includeExternal? }`
   (201 with `id`, `version`, `recordCount`, `contentHash`). The trainer lists them and reads:
   - `GET /training/datasets/{id}/manifest` (JSON): `format` (`modularblazor.ai.dataset/2`), `capability`, `version`, `consentLevel`,
     `filters`, `records`, `perCulture`, `perDisposition`, `excluded` (`expired`, `noConsent`, `external`, `disposition`, `filtered`,
     `sensitive`, `duplicate`, `overLimit`, `postGone`), `inputs` (`fullText`, `changed`, `noPost`, `sensitiveText`, `overBudget`),
     the shape of a `line`, and `contentHash`;
   - `GET /training/datasets/{id}/data` (`application/x-ndjson`): one pair per line,
     `{ "culture", "postKind"?, "input", "title"?, "texts"?, "output", "draft"?, "disposition" }`. `input` is the title and the start
     of the text (at most 600 characters, what A4 keeps). `title` and `texts` are the post's whole title and texts, cleaned and cut
     as the SEO prompt cuts them, present only when the post read again at export still hashes to what the model saw; train with
     them when present, else with `input` (format 1 has only `input`). `output` the values the editor kept (for SEO the `seo` group's values as JSON), `draft`
     what the assistant proposed, only when the editor changed it. No user, job, tenant or time.
   The trainer checks `SHA-256(data) == contentHash` and refuses a mismatch. The prompt it trains with must be the one the module
   uses for the capability (see `SeoCapability`): the pairs carry the inputs and the answers, not the prompt.
3. **Train.** QLoRA on `baseModel` (the model the tenant is served now, e.g. `qwen3:4b`). The adapter is served by the **same
   Ollama the tenant's route uses**, under a new model name (a Modelfile with `ADAPTER`, or a merged, quantized GGUF), e.g.
   `qwen3-4b-seo-<tenant>-v3`. Load it into Ollama before registering; nobody is served by it yet.
4. **Register.** `POST /training/adapters { capability, datasetId, baseModel, servingModel, datasetHash }`: a `candidate`. Refused
   when the hash is not the dataset's, the serving name is taken or equals the base model, or the tenant's consent is `none`.
5. **Evaluate.** Run the fixed eval set twice, on the model being replaced (`baseline`: the active adapter's name if one serves,
   else `baseModel`; `GET adapters/{id}/gate` shows it as `baselineModel`) and on the candidate:
   ```
   dotnet run -c Release --project eval/Ai.Eval -- --model qwen3:4b --report baseline.json --role baseline
   dotnet run -c Release --project eval/Ai.Eval -- --model qwen3-4b-seo-acme-v3 --report candidate.json --role candidate
   ```
   and `POST /training/adapters/{id}/eval` each file's content:
   `{ role, model, evalSet, evalSetHash, cultures: { "ar": { n, schemaPass, lengthPass, keywordF1, p95Seconds }, "en": {...} } }`.
6. **Gate.** `GET /training/adapters/{id}/gate` → `{ passed, failures[], baselineModel }`. It reads the newest report of each role.
7. **Promote** (admin). `POST /training/adapters/{id}/promote`: 409 with the failures unless the gate passes, the dataset still
   exists and the consent still allows an adapter. On success the adapter serves `Ai:Training:InitialRolloutPercent` (10) % of the
   tenant's users; widen with `POST adapters/{id}/rollout { percent: 50 | 100 }`.
8. **Rollback** (admin, one action). `POST /training/rollback/seo` retires the active adapter and serves the model it replaced:
   the previous adapter again at 100 %, or the base model. The answer names the model now serving.

## Shared adapters (contributing tenants only)

One adapter trained on the `contribute` datasets of several tenants. The tool runs it with one `ai.train` token per tenant
(env `AI_TRAINING_TOKEN_<TENANT>`); the module never learns who else contributed.

1. **Prepare** (`prepare-shared --tenants a,b --capability seo --out DIR`): each tenant's `GET status` must say `contribute`; its
   newest `contribute` dataset is read and hash-checked; all pairs become one `train.jsonl`, and `sources.json` (operator side
   only) records tenant, dataset id, version and content hash per source.
2. **Train and publish** as above (`train` checks every source still contributes and every window is open). The proposed
   serving name is `<base>-<capability>-shared-<8 hex of the sources' hash>`.
3. **Register in each tenant** (`register-shared`): `POST /training/adapters { capability, datasetId, baseModel, servingModel,
   datasetHash, sources: [contentHash, ...] }` with that tenant's own dataset. Refused (403) unless the tenant's consent is
   `contribute` now; invalid unless the dataset is `contribute`-level, is one of the sources, and there are at least 2 (at most
   256) sources, each a SHA-256 hex. The adapter is `kind: "shared"` and shows `contributors` (the number of sources).
4. **Evaluate, gate, promote, roll out, roll back** per tenant, as for an own adapter.
5. **Withdrawal** (`sync-shared --work DIR`, run regularly): a source withdrew when its tenant's consent is no longer
   `contribute` or its dataset is gone (lowering consent deletes the datasets above the new level; a candidate's or active
   adapter's dataset is never pruned otherwise). For each, the tool calls `POST /training/shared/withdrawals { source }` in every
   other source tenant: their shared adapters trained on it get `retireBy` = now + `Ai:Training:SharedWithdrawalDays` (14; an
   earlier deadline stays; repeating it changes nothing). Then prepare again without that tenant, train, gate and promote
   before the deadline. Exit code 3 means withdrawals were reported.

## The gate (strict, per culture)

On the same eval set (`evalSetHash`), with the same number of posts, at least `Ai:Training:Gate:MinEvalPerCulture` (30) per
culture, the candidate must, in **every** culture of the baseline report:

| Metric | Rule | Setting |
| --- | --- | --- |
| schema pass rate | ≥ the baseline's | |
| length rules pass rate | ≥ the baseline's | |
| keyword F1 | ≥ the baseline's + 0.03 | `Ai:Training:Gate:MinKeywordF1Gain` |
| p95 latency | ≤ 1.5 × the baseline's | `Ai:Training:Gate:MaxP95Ratio` |

The baseline report must be for the model being replaced and the candidate report for the adapter's serving name.

## Serving

For a job of a tunable capability, the router asks for the active adapter only when the route is the local Ollama (an external
route is never changed) and the tenant's consent **now** is `own-adapter` or `contribute`. A user is inside the rollout when
`SHA-256(tenant|user|capability|adapterId)` mod 100 < the percent: sticky, and a wider step keeps everyone who was in. Users
outside get the model the adapter replaced. The job's `servedBy` names the model, so feedback records what served it.
A shared adapter serves only while the tenant's consent is `contribute`, and not at or after its `retireBy`: then the route's own
model serves. A candidate with a `retireBy` is not promoted (409).

## Consent

| Consent (`trainingConsent`) | Dataset levels allowed | Adapter serves |
| --- | --- | --- |
| `none` (default) | none (export 403) | no |
| `ownAdapter` | `own-adapter` | yes, this tenant only |
| `contribute` | `own-adapter`, `contribute` | yes, own or shared |

A record enters a dataset only if its **consent snapshot** (the consent when the editor decided) reaches the dataset's level, and
only if no text in it would be touched by the redaction rules (an e-mail, a phone or account number, a key, a token): such a
record is left out whole. Lowering the consent deletes the datasets above the new level, refuses reading the rest above it, and
switches the adapter off at once (it stays registered). Lowering it from `contribute` switches a shared adapter off for this
tenant at once, and its data leaves the next shared version (its contribute datasets are deleted).


## Retention

A dataset version is immutable (no field can change); a new export is a new version. When one is made, versions older than the
newest `Ai:Training:KeepDatasetVersions` (3) are deleted unless a candidate or active adapter was trained on them. A dataset in
use cannot be deleted. The records themselves follow `Ai:FeedbackRetentionDays`.
