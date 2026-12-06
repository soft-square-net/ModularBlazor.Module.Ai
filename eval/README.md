# Evals

Five suites, chosen with `--suite`: `seo` (the default), `formats`, `compose`, `analyze` and `keywords`.

## SEO

Picks the default local model for SEO suggestions, and catches regressions in the prompt and the schema handling.

### The data

`data/seo-ar.jsonl` and `data/seo-en.jsonl` hold 32 short news posts each, in Modern Standard Arabic and in English.
Every post comes with the values an editor would write for the starter post kind's `seo` group: a `description` and
the names of its `keywords`. The posts are invented local news (transport, health, weather, economy, sport, culture),
so they name no real people. Add posts in the same shape. The references follow the newsroom's rules: a description of
70 to 160 characters (the field allows 300), and 3 to 5 keywords.

### Running it

The tool runs the module's own `SeoCapability`: the same prompt, JSON schema, answer parsing and repair retry as in
production. Content is replaced by the posts above, and DynamicFields by the starter post kind, whose `seo` group has
`description` (required, at most 300 characters) and `keywords` (Keyword references: concept ids). As in production,
the model writes the description and proposes keyword *names*; it never writes the keywords' ids.

```powershell
ollama pull qwen3:14b
dotnet run -c Release --project eval/Ai.Eval -- --model qwen3:14b
```

| Option | Default | |
|---|---|---|
| `--endpoint` | `http://localhost:11434` (or `OLLAMA_ENDPOINT`) | the Ollama server |
| `--model` | `qwen3:8b` | the model to evaluate |
| `--culture` | both | `ar` or `en` only |
| `--limit` | all | the first N posts of each language |
| `--min-schema` | `0` | exit code 1 when the schema pass rate is lower (for CI) |

Each answer and its scores go to `eval/results/{model}-{time}.jsonl` (not committed). The summary has one line per
language:

| Column | Meaning |
|---|---|
| schema | the description passed the field's check (required text, at most 300 characters), after at most one repair |
| lengths | the description is 70 to 300 characters |
| kw F1 | token F1 between the proposed keyword names (the candidates the editor looks up) and the reference keywords. Arabic is normalized first: diacritics, alef forms, taa marbuta, alef maqsura and the article are ignored. |
| p50 s, p95 s | seconds per post, including the repair |
| tokens | input and output tokens, as Ollama reports them |

### What decides the default

Plan A1 sets the target: a valid proposal in under about 10 s on the 16 GB profile, in both languages. A model qualifies
for the default if it reaches:
- a schema pass rate of at least 95%;
- length rules met for at least 80% of posts;
- p95 latency under 10 s.

Keyword F1 compares models with each other; it is not a pass mark. If no local model qualifies for Arabic, set the
tenant's SEO policy to "local, then external" and use an external provider (A4).

## Page formats (`--suite formats`)

Checks that a local model creates **valid** page formats (the Personalized Formatter's "Create") for every starter post
kind, in Arabic and in English. It runs `FormatCapability.CreateAsync`: the same prompt, schema, safe fixes, checks and
repair round as the `format` job.

### The data

- `data/formats/kinds/{kind}.json`: the eight starter post kinds as DynamicFields publishes them (the `field` of
  `GET /api/dynamicfields/fields/{key}/versions/{n}`), from DynamicFields' starter library. Refresh them when the
  starter library changes.
- `data/formats/cases.jsonl`: 32 cases, each kind in `ar` and `en` with two post profiles (short and text-heavy, or
  long and media-heavy: words, images, videos, audio, galleries, quotes, sections), some with a device or a name.

Every case is shown the kind's starter page (`StarterExample`, the arrangement of DynamicFields' starter `full`
display) as its one example, as a tenant that has only the starter displays would be. A tenant with no page display
at all gets the same page as its example in production.

### Running it

```powershell
dotnet run -c Release --project eval/Ai.Eval -- --suite formats --model qwen3:4b
```

The options are the SEO suite's (`--endpoint`, `--model`, `--culture`, `--limit`, `--min-schema`: the least valid
rate). Each tree and its scores go to `eval/results/formats-{model}-{time}.jsonl` (not committed).

| Column | Meaning |
|---|---|
| valid | the final tree passes the module's copy of DynamicFields' display rules, the SEO roles as errors: what Apply would send |
| model | the model's tree passed after the safe fixes and at most one repair (and showed the body), before missing roles or the body were added |
| first | it passed on the first answer |
| body | the final tree shows the post's body (a children node; added at the end as a last resort) |
| new | it differs from the example it was shown |
| nodes | average nodes per tree |
| p50 s, p95 s | seconds per case, including the repair |
| tokens | input and output tokens |

`valid` must be 100%: an invalid tree is never saved, so a miss is a format the editor does not get. `model` shows how
much the model itself gets right; `new` that it does not just copy the example.


## Compose and rephrase (`--suite compose`)

Runs the module's `ComposeCapability` (the same prompt, reasoning filter and cleaning as in production) on the SEO
posts above, twice each and in both languages: **compose** writes the description from nothing (plain text, at most
300 characters), **rephrase** rewrites the reference description in a shorter style. Search is not used.

```powershell
dotnet run -c Release --project eval/Ai.Eval -- --suite compose --model qwen3:4b --limit 6
```

| Column | Meaning |
|---|---|
| ok | a text came back with no issue raised |
| lang | the text is in the post's language (Arabic script for `ar`, Latin only for `en`) |
| clean | no reasoning block, markup, code fence, markdown bold or surrounding quotes |
| fits | at most 300 characters |
| changed | (rephrase) the text differs from the one it was given |
| first p50/p95 | seconds until the first text reached the job's output (the plan wants under about 1.5 s) |
| total p95 | seconds for the whole run |

Each text and score goes to `eval/results/compose-{model}-{time}.jsonl`. `--min-schema` applies to the `ok` rate.

## Analysis (`--suite analyze`)

A smoke run of `AnalyzeCapability` on two posts per language, with an invented view of three parts: `explain` on two
studio findings (contrast, a long description) and `style`. It passes when every finding has an explanation and `style`
returns layout changes, and prints the explanations and the fixes (pinned tokens only) for a person to judge. Set
`ANALYZE_EVAL_RAW=1` to see the model's raw answer. With qwen3:4b the explanations are good in both languages; the model
often offers no layout fix for a contrast finding (it answers `layout` with no changes), which the panel shows as an
explanation only.

## Keyword suggestions (`--suite keywords`)

Checks the `keywords` job (phase A3): that it prefers existing concepts, offers none twice, and what the similar posts'
votes add, in Arabic and English.

### The data

- `data/keywords/concepts.json`: 44 concepts with their shown labels in Arabic and English (alternate names included),
  the kind of list a newsroom's Keywords module holds.
- `data/keywords/posts.jsonl`: 32 short invented news posts in each language (eight topics, four posts each), each with
  the ids of the concepts its editor tagged it with (2 to 5, the reference). Some tags are implicit (a post about a
  match is tagged Football without the word), and some names in the text are in no concept (Delta, Ghana, Mali): they
  must come back as new names.

Both sets were written together for this eval, so the numbers compare runs with each other; they do not predict a
newsroom's own accuracy.

### Running it

It runs the module's own `KeywordsCapability` and `RelatedConceptsReader`, so the prompt, the schema, the parsing, the
matching and the voting are production's. Keywords and Search are simulated:

- **Keywords**: `POST /concepts/match` is re-implemented over the list above with Keywords' scoring (1 equal, 0.8 /
  0.7 / 0.5 for containment, `exact` when a shown label equals the name, Arabic letter forms folded), and the lookup
  of names by id.
- **Search**: the other posts of the same language, ranked by cosine similarity of their `bge-m3` vectors (Ollama
  `/api/embed`) to the post's text, the post itself left out. Their concepts are what the reader finds in the "Keyword
  value", exactly as it would in Content.

```powershell
ollama pull qwen3:4b
ollama pull bge-m3
dotnet run -c Release --project eval/Ai.Eval -- --suite keywords --model qwen3:4b --embed-endpoint http://localhost:11434
```

| Option | Default | |
|---|---|---|
| `--endpoint` / `--model` | `http://localhost:11434` / `qwen3:8b` | the chat model |
| `--embed-endpoint` / `--embed-model` | `http://localhost:11434` / `bge-m3` | the embeddings Ollama (for the similar posts) |
| `--votes` | `5` | similar posts that vote (`Ai:KeywordVotePosts`) |
| `--culture`, `--limit` | both, all | `ar` or `en` only; the first N posts of each language |
| `--min-f1` | `0` | exit code 1 when F1 with votes is lower, or when anything is offered twice |

The model answers once per post and that answer is ranked twice, without and with the votes, so the difference is
the votes alone. Each answer goes to `eval/results/keywords-{model}-{time}.jsonl` (not committed).

| Column | Meaning |
|---|---|
| prec, recall, F1 | of the **existing concepts offered** (suggestions with a concept id) against the post's reference ids, summed over the posts. Names no concept has are not counted: they are new names for the editor. |
| exist/p, new/p | existing concepts and new names offered per post |
| dups | the same concept offered twice, or two new names that read alike (must be 0) |
| shadow | a new name that is really a shown label of a concept (must be 0) |
| votes-only | concepts offered by the votes alone (the model did not name them): right / offered |

### Result (qwen3:4b on an RTX 4050 6 GB, Ollama 0.9.0, bge-m3, 2026-12-06)

| culture | posts | run | prec | recall | F1 | exist/p | new/p | dups | shadow | votes-only |
|---|---|---|---|---|---|---|---|---|---|---|
| en | 32 | model only | 1.00 | 0.59 | 0.75 | 1.9 | 2.8 | 0 | 0 | |
| en | 32 | + votes | 0.96 | 0.70 | 0.81 | 2.3 | 2.4 | 0 | 0 | 3/4 |
| ar | 32 | model only | 1.00 | 0.60 | 0.75 | 1.9 | 2.8 | 0 | 0 | |
| ar | 32 | + votes | 1.00 | 0.72 | 0.84 | 2.3 | 2.4 | 0 | 0 | 3/3 |
| all | 64 | model only | 1.00 | 0.60 | 0.75 | 1.9 | 2.8 | 0 | 0 | |
| all | 64 | + votes | 0.98 | 0.71 | 0.82 | 2.3 | 2.4 | 0 | 0 | 6/7 |

The model alone is precise and misses the implicit tags; the votes add about 11 points of recall for 2 points of
precision, by turning new names that were really existing concepts ("heavy rain" is Rain) into those concepts, and by
offering the few concepts nearly all similar posts carry. About 5 s per post (p50), the model's time only; the votes
run while it works. Nothing is duplicated.
