# SEO eval

Picks the default local model for SEO suggestions, and catches regressions in the prompt and the schema handling.

## The data

`data/seo-ar.jsonl` and `data/seo-en.jsonl` hold 32 short news posts each, in Modern Standard Arabic and in English.
Every post comes with the values an editor would write: `metaTitle`, `metaDescription` and `keywords`. The posts are
invented local news (transport, health, weather, economy, sport, culture), so they name no real people. Add posts in
the same shape. The references follow the newsroom's rules: a title of 20 to 60 characters, a description of 70 to
160 characters, and 3 to 5 keywords.

## Running it

The tool runs the module's own `SeoCapability`: the same prompt, JSON schema, answer parsing and repair retry as in
production. Content is replaced by the posts above, and DynamicFields by a newsroom article field whose `seo` group has
`metaTitle` (at most 60 characters), `metaDescription` (at most 160) and `keywords` (at most 8, each at most 40).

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
| schema | the answer passed the field's check (required values, types, limits), after at most one repair |
| lengths | the title is 20 to 60 characters and the description 70 to 160 |
| kw F1 | token F1 between the proposed and the reference keywords. Arabic is normalized first: diacritics, alef forms, taa marbuta, alef maqsura and the article are ignored. |
| p50 s, p95 s | seconds per post, including the repair |
| tokens | input and output tokens, as Ollama reports them |

## What decides the default

Plan A1 sets the target: a valid proposal in under about 10 s on the 16 GB profile, in both languages. A model qualifies
for the default if it reaches:
- a schema pass rate of at least 95%;
- length rules met for at least 80% of posts;
- p95 latency under 10 s.

Keyword F1 compares models with each other; it is not a pass mark. If no local model qualifies for Arabic, set the
tenant's SEO policy to "local, then external" and use an external provider (A4).
