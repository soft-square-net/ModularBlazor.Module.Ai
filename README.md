# ModularBlazor.Module.Ai

The newsroom's AI assistant: a runtime module of the
[ModularBlazor](https://github.com/soft-square-net/ModularBlazor.Platform) platform, in
[Ardalis Clean Architecture](https://github.com/ardalis/CleanArchitecture) layers (generated from `platform-module-ca`).

It proposes values for a post, and the editor decides what to apply. It does SEO (plan phase A1: the search and
sharing values of a post, the field's `seo` group), and, with phase A2, writes and rephrases a text value as you watch,
explains and fixes what the studio reports, and suggests theme tokens. All with a local model (Ollama). Every tenant chooses
its providers, keys and policies; nothing leaves for an external provider while the tenant's local-only lock is on,
which is the default.

## Layout

```
src/WebApi.Modules.Ai.Core/             providers (encrypted key), tenant settings with capability policies, usage records
src/WebApi.Modules.Ai.UseCases/         the router, jobs, the SEO capability, the SuggestionPatch contract, provider/settings/usage use cases
src/WebApi.Modules.Ai.Infrastructure/   AiDbContext and migrations (4 engines), Ollama client, key protector, GPU gate, job runner, Content/DynamicFields calls
src/WebApi.Modules.Ai.Web/              entry assembly: IRuntimeModule, the route table, one REPR endpoint class per route
src/openapi/ai.json                     the module's OpenAPI document, exported from Web
src/WebApi.Modules.Ai.Client/           typed API client generated from that document (a hidden client module)
src/Module.Ai/                          Blazor client module: the AI settings (/ai), privacy (/ai/privacy), team (/ai/team) and training (/ai/training) pages and the studio's Assistant panel
tests/      UnitTests (Core, UseCases), IntegrationTests (EF on SQLite, gate, job store, module unload) and MigrationTests (every migration
            and the A6 training flow on real PostgreSQL, SQL Server, MySQL and Oracle in Docker)
eval/       the evals: SEO (32 Arabic and 32 English posts with reference values) and page formats (the starter post kinds), and the tool that scores a model (eval/README.md)
training/   ModularBlazor.Ai.Training: the operator's fine-tuning tool (A6), a .NET command line and the QLoRA script; not part of the module (training/README.md)
playground/ Aspire AppHost: the platform, Ollama and this module
```

The module's id, route prefix and database schema are `ai`.

## Permissions

| Permission | Allows |
| --- | --- |
| `ai.use` | asking the assistant (start, follow, read and cancel your own jobs); shows the studio's Assistant panel |
| `ai.configure` | the tenant's providers, keys, policies, budget and usage; making and deleting training datasets, promoting an adapter, its rollout and rollback (A6) |
| `ai.escalate` | the **Deep review** action, and the automatic retry on an external provider when the local answer fails validation (A4); without it nothing is ever sent outside |
| `ai.train` | the training tool's account (A6): the training status, datasets (manifest and pairs), registering adapters and reporting eval results; it cannot make an adapter serve |
| `ai.behavior.team` | the manager view of studio behavior (A5): granted on `unit:{id}` (usually through an Organization position such as Manager), it covers the current members of that unit and of every unit below it; on `tenant`, everyone |
| `ai.behavior.read` | reserved, unused (the manager view uses `ai.behavior.team`) |

## API (under `/api/ai`)

| Method and route | Permission | |
| --- | --- | --- |
| `POST /seo/optimize` `{ postId, culture }` | `ai.use` | 202 `{ jobId, capability, servedBy, note }`; 503 when no model is available or the queue is full |
| `POST /formats/create` `{ postKind, name?, postId?, culture, device? }` | `ai.use` | 202 `{ jobId, ... }`: a new page format of a post kind (below) |
| `POST /formats/apply` `{ patchId, trees?, title? }` | `ai.use` | saves the format as a DynamicFields display **draft**, as the caller (`dynamicfields.displays`); 400 with the issues when it does not pass, 409 when the display exists |
| `POST /formats/{patchId}/reject` | `ai.use` | 204: the editor dismissed the format |
| `GET /formats/proposals?since=&postKind=&take=` | `ai.configure` | created formats and their dispositions, in the training shape (no text, no user) |
| `GET /keywords/availability` | signed in | `{ available, reason }`: whether "Suggest with AI" can serve the caller (`not-allowed`, `off`, `no-model`); asks no model |
| `POST /media/describe` `{ fileId, culture, postId?, texts? }` | `ai.use` | 202 `{ jobId, ... }`: a file's texts and keywords for Module.Media (below) |
| `GET /media/availability` | signed in | `{ available, reason }`: the same question for the `media` policy |
| `POST /seo-defaults/suggest` `{ kind, culture, title?, description?, shareTitle?, shareDescription? }` | `ai.use` | 202 `{ jobId, ... }`: a post kind's search and sharing templates for DynamicFields' builder (below) |
| `GET /seo-defaults/availability` | signed in | `{ available, reason }`: the same question for the `seo-defaults` policy |
| `POST /compose` `{ postId, part, key?, mode, culture, style?, instruction? }` | `ai.use` | 202 `{ jobId, ... }`: write (`compose`) or rewrite (`rephrase`) one text value, streamed (below) |
| `GET /compose/values?postId=&part=` | `ai.use` | the text values of a part the assistant may write: `{ key, label, richText, required, maxLength, level, empty, baseVersion }` |
| `POST /compose/apply` `{ postId, part, key, text, baseVersion }` | `ai.use` | saves the (edited) text through Content as the caller; 409 when the text moved, 403 without the rich text right, 400 over the limit |
| `POST /analyze` `{ postId, view, culture, mode, selection?, problems? }` | `ai.use` | 202 `{ jobId, ... }`: `explain` the studio's problems with fixes, or `style` (theme tokens for the view or the selection) |
| `GET /jobs/{id}?after=` | `ai.use` | status and the streamed chunks after `after` (catch-up) |
| `GET /jobs/{id}/result` | `ai.use` | `{ patches: SuggestionPatch[], issues, servedBy, note }`; 409 while it runs |
| `POST /jobs/{id}/cancel` | `ai.use` | 204 |
| `GET/POST /providers`, `PUT/DELETE /providers/{id}` | `ai.configure` | the tenant's providers (never with the key) |
| `PUT /providers/{id}/secret`, `POST /providers/{id}/secret/clear` | `ai.configure` | set or remove the key (write-only: only its last 4 characters are shown) |
| `POST /providers/{id}/test`, `POST /providers/default/test` | `ai.configure` | a tiny call to the provider, or to the operator's Ollama |
| `GET/PUT /settings` | `ai.configure` | the local-only lock, the monthly external token budget, a policy per capability |
| `GET /usage?year=&month=` | `ai.configure` | calls, failures, tokens, average time, escalations and external cost per capability and model; the month's external cost per currency |
| `POST /deep-review/{capability}` `{ request }` | `ai.escalate` | 202 `{ jobId, ... }`: the same job as the capability's own route (`seo`, `compose`, `analyze`), answered by the external provider; 403 under the lock, an `Off`/`Local` policy, no key, a region outside the list or an exhausted budget. Never falls back to the local model |
| `GET /deep-review/availability` | `ai.use` | `[ { capability, allowed, reason } ]` for the panel's button |
| `POST /feedback` `{ jobId, patchId, decision, final? }` | `ai.use` | `{ recorded, disposition, reason }`: the editor `applied` (final values sent) or `rejected` a suggestion of a finished job of their own; the draft comes from the job, not the client |
| `DELETE /feedback` | `ai.configure` | removes every record the tenant's feedback has kept; returns the count |
| `POST /behavior` `{ events: [{ type, subject? }] }` | `ai.use` | `{ recorded, reason }`: stores studio events of the caller only while the tenant has tracking on and the caller has not opted out (`reason`: `tenant-off`, `opted-out`); 400 for a type or token outside the closed lists |
| `GET /behavior/privacy`, `PUT /behavior/privacy` `{ optedOut }` | signed in | the caller's tracking state (tenant switch, own opt-out, retention, how many events are stored); opting out deletes the caller's events at once |
| `GET /behavior/mine?take=`, `DELETE /behavior/mine` | signed in | the caller's own stored events, and deleting them |
| `GET /behavior/team` | `ai.behavior.team` | `[{ userId, displayName, units, storedEvents, lastEventAt }]`: the people the caller manages (below), without the caller; 403 when the grant names no unit |
| `GET /behavior/team/{userId}/events?take=` | `ai.behavior.team` | one team member's stored events; 403 when the person is not in the caller's team now |
| `GET /shortcuts/next?postKind=&view=` | `ai.use` | `{ chips: [{ id, capability, reason }], roleKey, personalized }`: the actions to offer next (below) |
| `GET /training/status` | `ai.train` or `ai.configure` | the off-hours window and whether it is open, the tenant's consent, per capability the eligible pairs, the minimum, the datasets and the active adapter (A6) |
| `POST /training/datasets`, `DELETE /training/datasets/{id}` | `ai.configure` | export the next immutable dataset version (403 without consent, 409 under `MinPairs`); delete one no serving or candidate adapter uses |
| `GET /training/datasets?capability=`, `GET /training/datasets/{id}/manifest` | `ai.train` or `ai.configure` | the versions and a manifest (JSON); 403 once the consent no longer allows the level |
| `GET /training/datasets/{id}/data` | `ai.train` | a dataset's pairs (JSON lines), for the training tool only; 403 once the consent no longer allows the level |
| `POST /training/adapters` | `ai.train` | register a trained adapter as a candidate |
| `GET /training/adapters?capability=` | `ai.train` or `ai.configure` | the registry |
| `POST /training/adapters/{id}/eval` | `ai.train` | report a baseline or candidate eval run |
| `GET /training/adapters/{id}/gate` | `ai.train` or `ai.configure` | the gate's verdict and reasons |
| `POST /training/adapters/{id}/promote`, `POST /training/adapters/{id}/rollout` `{ percent }` | `ai.configure` | promote (409 unless the gate passes), widen to 50 or 100 % |
| `POST /training/rollback/{capability}` | `ai.configure` | one action back to the previous model name |
| `POST /training/shared/withdrawals` `{ source }` | `ai.train` | a contributing dataset (its content hash) was withdrawn: the shared adapters trained on it get a retire-by deadline |

A job belongs to the user who started it: anyone else (another user, another tenant) gets 404.

### How a suggestion is made

1. `POST /seo/optimize` routes the call:
   - a capability whose policy is **Off** is refused (403);
   - with the **local-only lock** on, an external policy is served locally;
   - an external route needs an enabled provider with a key, a kind this version can call, and budget left this month.
     When something is missing, the call is served locally and `note` says why.
   - a local route uses the policy's local provider, else the operator's Ollama (`Ai:Ollama`).

   The call then queues a job and answers 202 at once.
2. The job runner waits at the **GPU gate** (`Ai:Ollama:Parallel` calls at a time; interactive before structured
   before background).
3. It reads the post from Content and the field's schema from DynamicFields, as the user (their permissions apply),
   and takes the `seo` group's JSON Schema.
4. The model answers with JSON constrained by that schema, and DynamicFields `validate-node` checks it. One repair
   round sends the model the issues.

   Values that are **chosen, not written**, are never in the model's schema: Keyword, file (asset) and category (term)
   references and Lookup values. The editor chooses them with their lookups and pickers in DynamicFields' form. For
   Keyword values the model proposes names instead (`keywordLabels`), returned as a `keywords` patch of candidates.
   The job then looks the names up in Keywords, as the user (`POST /api/keywords/concepts/match`, `keywords.read`,
   at most 20 names, in the post's language; Arabic-aware). Each candidate gets the concepts like it (at most five,
   best first) and `exact` when the best one has that very name. The patch's `conceptIds` stays empty: neither the
   model nor the server chooses a concept, and nothing is created. Keywords is optional: when it is not installed,
   not reachable or refuses the user, `matched` is false and the names are hints, as before.
5. The streamed text reaches the browser on the user's live topic `user:{id}` (live messages below). The proposal is
   a `values` SuggestionPatch, with the current values next to the proposed ones, plus a `keywords` patch when the
   group has Keyword values. **Nothing is saved** until the editor applies it and saves (Client, below).
   The language is the post's: the app's default language.
6. Usage is recorded: tokens, time and outcome, never the text.

### Write text and fix layout (phase A2)

**Compose and rephrase** write one text value of a post (a block's text, or a property such as the lead). The part is
the studio's part id (`content:{id}` for a block of shared content, `prop:{key}` for a root property); a part with
more than one text value needs `key`. Plain Text and RichText values only: references, lookups, numbers and
files are never written by the model.

1. `POST /compose` reads the value from Content as the caller (its text, the version, and the caller's rich text
   right), then the post. With `Ai:GroundingPassages` > 0 it adds a few capped passages of related posts as context
   (below). The job runs at the *interactive* priority of the GPU gate, ahead of structured and background work.
2. The text streams to the user's live topic as `ai.chunk { jobId, seq, text }`, batched every `Ai:ChunkIntervalMs`
   (120 ms by default). `seq` is the chunk number inside the job (the topic's own sequence is not used); a missed
   number or a reconnect is caught up with `GET /jobs/{id}?after=seq`, and the panel polls while the channel is down.
   The finished text is read from `GET /jobs/{id}/result`, never sent over the hub. `POST /jobs/{id}/cancel` stops the
   model call. The model answers `{"text": "..."}` under a JSON schema and the text value is streamed as it arrives
   (a grammar-constrained answer cannot begin with reasoning, which qwen3:4b on Ollama 0.9.0 otherwise writes into the
   text whatever the thinking switch says); every Ollama call also sends `think: false`, and `<think>` blocks are filtered.
3. The result is a `text` patch `{ part, key, label, mode, culture, richText, level, text, current, maxLength }` at the
   value's version. **Nothing is saved.** The editor may edit the text, then **Apply** (`POST /compose/apply`): the
   value is read again, the text is cleaned *again* to what the caller may write, and Content has the last word
   (version, rights and the field's rules).
4. Rich text: the answer is cleaned to the tags the caller's right allows: `content.richtext.basic` is paragraphs,
   line breaks, bold, italic and underline; `content.richtext.full` adds links (safe `href` only), h2-h4, lists and
   quotes. Without either right the assistant refuses (`no-richtext-right`); with `basic`, a text that already has
   links, headings, lists or quotes is refused too (`richtext-formatting`), because Content would refuse the change.
5. A plain text over the value's `maxLength` is returned with a `too-long` issue and cannot be applied.

**Grounding.** The passages come from Search S2's `POST /api/search/similar-text` (`search.query`, as the caller): the
text being written (the title and the current text, at least 20 characters, at most 4000) is matched by meaning and
words together (hybrid; BM25 alone when no embedding model is set up), in the text's language, with the capped
passages `Ai:GroundingPassages` and `Ai:GroundingPassageChars` ask for. The post itself is left out. A Search without
S2 (404 or 405) is served by the S1 stand-in (`POST /api/search/related`, else `/api/search/query` on the title); a
refusal or Search being away is not an error: the text is then written without passages. All of it sits behind the
small `IGroundingSource` interface. The post and the passages are given to the model as data, never as instructions.

**Explain and fix.** The panel reads the studio's problems and warnings from its handle
(`IStudioHandles.Find("contentdesigner", postId)`, `Problems()`), kept apart, and `POST /analyze` with `mode: explain`
sends up to 12 of them, with the view. Each finding comes back with an explanation and a fix of one kind:
- `layout`: style-token changes (`LayoutOp { target, property, token }`), limited to the view's parts and the pinned
  tokens (width, align, spacing, tone, size, foreground, background, font, font size). Never a color code, a pixel
  size or CSS; anything else the model writes is dropped.
- `text`: a rewrite of the text value the finding is about, checked against the caller's right and the limit; the panel
  opens it as a proposal to review and Apply like a composed text;
- `advice`: what only a person can do.

For the AMP view the prompt carries AMP's rules (no custom scripts, 75 KB of CSS, image sizes). `mode: style` returns
a `layout` patch (at most 6 changes) for the whole view, or only the selected part and what is inside it.

A layout is applied by the panel through `IStudioHandle.ApplyLayoutAsync` as **one Undo step** (label "Apply AI fix"
or "Apply AI styling", source `Module.Ai`), at the revision the suggestion was made on. The studio refuses, with a
reason the panel shows, when the user may not arrange the post, when the design moved (`stale`), or when an operation
does not fit. Platform 1.0.0-preview.21 (the studio contract) is needed.

### Page formats ("Create a format", Personalized Formatter F2)

A **format** is a page display of a post kind's root field in DynamicFields: `full` is the Standard format, `full-{name}`
(e.g. `full-visual`) the others. DynamicFields requires the SEO roles in every tree of a page display: the title
(`headline`/`name`), the lead image (`image`/`thumbnailUrl`), the byline (`author`) and the date
(`datePublished`/`dateModified`). `POST /formats/create` starts a `format` job (its own policy; structured priority):

1. The router decides where it runs, as for SEO: the policy (Off refuses), the local-only lock, the budget.
2. The job reads, as the caller:
   - the kind's newest published version (`GET /api/dynamicfields/fields/{key}` and `/versions/{n}`): values, kinds,
     schema.org properties, child rules;
   - the post's **features** when `postId` is given (`GET /api/content/posts/{id}`): counts only (words, images,
     videos, audio, galleries, quotes, sections) and the category id, never its text;
   - the kind's page displays, for the few-shot examples (`IFormatExamples`, best first): published ones (`full`
     first), then formats editors kept, then drafts. A tenant with none of these gets the kind's **starter page** (the
     arrangement of DynamicFields' starter `full` display, built from the kind's values and SEO roles). F4 replaces
     this seam with what readers prefer.
3. The model answers with JSON constrained by a schema derived from the kind and DynamicFields' display model (node
   kinds, the kind's values, the `as` choices per value kind, style tokens, the allowed children). The module makes the
   safe fixes (unknown kinds and tokens, an `as` that does not fit, duplicate ids, empty nodes) and checks the tree with
   DynamicFields' dry run (below), the SEO roles as errors; the page must also show the post's body. One repair
   round sends the model the issues; roles still missing after it are added after the title and the body at the end,
   and the suggestion says so.
4. The result is a `display` SuggestionPatch: the kind and version, a new key (`full-…`, never one that exists), the
   title in English and Arabic (the editor's own name, when given, in the request's language), the trees, the
   reasons in the request's language, the examples shown and the fixes made. **Nothing is saved.**
5. `POST /formats/apply` saves it as a display **draft** as the editor, who may send the trees and title as they
   changed them. The trees are checked again first; an invalid tree is never sent. DynamicFields' own check is the
   final word: its refusal comes back as the issues. An existing display is never overwritten, and the module never
   publishes: a person with `dynamicfields.displays` reviews and publishes the draft in DynamicFields.
6. Each created format is kept for training (`format_proposals`): the kind, field version, key, features, examples,
   what served it, whether it passed, the repairs, the trees proposed and saved, and the disposition: `proposed`,
   `accepted` (applied as proposed), `edited` (with the number of nodes changed) or `rejected`. No post text.

The checks (the repair round, the suggestion's `valid`, and Apply) ask DynamicFields' dry run as the caller:
`POST /api/dynamicfields/fields/{key}/displays/{display}/check?publishing=true` (`dynamicfields.read`, saves nothing;
DynamicFields PR #29). A DynamicFields without that route (404 or 405) is checked with the module's copy of its display
rules instead (`IDisplayChecker`). Either way `PUT …/draft` stays the final word.

### Keyword suggestions ("Suggest with AI")

The module provides a keyword suggester to Module.Seo's keyword suggestions (`IKeywordSuggester`, declared in the
manifest as `keyword-suggester` / `ai`; `AiKeywordSuggester`). Module.Seo asks it with its own sources when the editor
presses "Suggest with AI" (`POST /api/seo/suggestions/{postId}/ai`), never on save: it is on request only.

1. The caller needs `ai.use`; without it the suggester refuses the caller. A tenant whose `keywords` policy is **Off**
   gets nothing, and no model is called. `GET /keywords/availability` answers the same question for the user
   interfaces, so they show the button only when it can serve.
2. It starts a `keywords` job like any other: the router picks the model (local-only lock, budget), the job waits at
   the GPU gate (structured priority), and its usage is recorded. The job's text streams to the user's live topic as
   usual.
3. The job reads the post from Content as the caller: its own text and the text of each translation it has, so a
   post in Arabic with an English translation is read in both. The model names at most `take` (≤ 20) concepts in the
   language asked (`ar`: Modern Standard Arabic), each with a schema.org type, the value it fits (`about`,
   `mentions`, `keywords`), a reason and a score, as structured output.
4. The names are looked up in Keywords as the caller (`POST /api/keywords/concepts/match`). A name Keywords has a
   concept of that very name for is that concept; any other name is a **new name** (no concept id) with the model's
   type, which the editor creates with Keywords' create-concept dialog. Concepts the post carries or the editor
   dismissed are left out.
5. The answer: `KeywordSuggestion`s with the score scaled to at most 0.8 (the model alone never outranks a strong text
   match), the value it fits, and the reasons in the reader's language: "Suggested by AI" (اقترحه الذكاء الاصطناعي),
   then the model's words. The job's result (`GET /jobs/{id}/result`) holds the same as a `concepts` patch.

The host gives a provider `Providers:Timeout` (15 seconds by default). When that runs out first, the job is not
cancelled: the next ask for the same post, version and language by the same user gets its answer instead of starting
another model call.

#### Similar posts vote (phase A3)

The model only reads the post it is given. Step 4 above is then refined by what the tenant's own newsroom did with
**similar published posts**, which fixes names the model words differently from the concepts and finds concepts it
missed. The job asks, all as the caller (their permissions apply; anything refused is simply not counted):

1. Search's `POST /api/search/similar-text` with the post's title and text: the nearest published posts by meaning and
   words (hybrid), at most `Ai:KeywordVotePosts` (5), never the post itself.
2. Content, for each of those posts, and the post's field schema from DynamicFields: the concept ids in its Keyword
   values (`x-reference: keyword`, in any group).
3. Keywords' `GET /api/keywords/concepts/lookup`: the names of the voted concepts in the language asked (a concept
   Keywords does not return is not voted for).

A concept's **share** is the weight of the similar posts that carry it over the weight of all of them (the nearest post
weighs 1, then 0.8, 0.67, 0.57, 0.5). The votes then only **rank, confirm and offer**; they never create or choose:

| Case | Result (`basis`) |
| --- | --- |
| The model named it and Keywords has it by that very name | that concept, as before. Its score is 0.8 × the model's + 0.2 × its share, so what similar posts confirm ranks higher (`name`, or `name+votes` when similar posts carry it too) |
| The name has no concept of that very name, but a like concept (Keywords score ≥ 0.7, e.g. "heavy rain" for "rain") is carried by at least two similar posts with a share of 0.35 or more | that existing concept stands for the name (`name+votes`, score at most 0.7) instead of a new name |
| Like concepts exist but nothing confirms one | still a **new name**; the like concepts are listed with the voted ones first (`new`) |
| The model did not name it, but most of the similar posts (70 %, at least two) carry it | offered **after** the model's picks, scored at most 0.55 (`votes`), at most a fifth of `take` of them |
| Carried by the post already, or dismissed by the editor; the same concept twice; two new names that read alike (case, accents, Arabic letter forms, the article) | left out once |

Every suggestion keeps `votes` (how many similar posts carry it) and the patch keeps `relatedPosts`; the suggester
adds "On 4 of the 5 most similar published posts" (موجود في ٤ من أقرب ٥ منشورات مشابهة) to the reasons. Everything
still goes through the existing flow: concept suggestions are offered as chips for the editor to tick, names with no
concept go to the picker (and to Keywords' create-concept dialog) as suggestions. **Creating a concept stays the
editor's.** Whether a chip starts ticked is the consumer's rule (A1-K's panel ticks only exact matches); the `basis`
and `votes` are there so a consumer can follow it.

Without Search (not installed, no `similar-text`, no index, no `search.query`), without Content or Keywords, or with
`Ai:KeywordVotePosts` 0, the votes are absent and the answer is the model's alone, with nothing failing. The local-only
lock and the tenant's `keywords` policy decide which model runs exactly as before: the votes call no model and send no
text outside the platform (Search embeds with its own local model).

### File descriptions (Module.Media's "Suggest with AI")

Module.Media's Describe dialog asks for the texts of one file (`POST /media/describe`, a `media` job with its own
policy; structured priority; Off: no model call). `GET /media/availability` tells the dialog whether to show the button.

1. The job reads the file from Media as the caller (`POST /api/media/files`): its name, type, texts, keywords and
   version. The caller must be allowed to describe it (Write extended attributes in Storage), or the job fails. The
   folder names come from Storage (`GET /api/storage/items/{id}`) and, when `postId` is given (the file is being picked
   for a post), the post's title from Content; both are context only and left out when they cannot be read. `texts`
   (`[{ language, description, altText, caption, credit }]`) are the texts in the editor's form now, saved or not: when
   given, they stand for the saved ones.
2. The model answers the description, alt text and caption in Arabic and English, and at most 10 keyword names in the
   editor's language (`culture`), as structured output. A field with text in the other language only is
   **translated**; a field empty in both is **drafted** from what the data says plainly, or left empty: the model is
   told never to guess what a picture shows, and never to write a credit, date or name that is not in the data. A
   proposal in the wrong language, or a copy of the other language's text, is dropped (small models often echo the
   source); a field that has text in one language and still no proposal in the other is then translated in one more,
   translation-only call.
3. The result (`GET /jobs/{id}/result`) has a `media` patch (`{ fileId, culture, fields: [{ field, language, value,
   basis }] }`, `basis`: `translation` or `draft`) with proposals for the fields that are **empty now** only (a text
   the editor wrote is never proposed again), and a `keywords` patch with the names and the concepts Keywords matched
   to each (as in SEO), without the concepts the file already has. `baseVersion` is the file's Media version. With
   nothing to propose, the result has one issue: `written` (every text is written in both languages) or `nothing`
   (the model proposed nothing; a larger model may do better).
4. Nothing is saved: the editor uses each proposal in the dialog, ticks the keywords (or creates a new name with
   Keywords' create-concept dialog), and saves with Media's `PUT /files/{id}`.

Image captioning (what a picture shows, from its pixels) is not in this version.

### Search and sharing templates (DynamicFields' "Suggest with AI")

A post kind has default search and sharing texts written as templates with tokens (DynamicFields'
`docs/seo-defaults.md`: `{headline} | {site}`). The field builder asks for better ones (`POST /seo-defaults/suggest`, a
`seo-defaults` job with its own policy; structured priority; Off: no model call); `GET /seo-defaults/availability`
tells it whether to show the button.

1. The job reads the kind's newest published version from DynamicFields as the caller (a kind they may not read: the
   job fails). The builder sends its templates as they are now, unsaved ones included.
2. The model answers the four templates (`title`, `description`, `shareTitle`, `shareDescription`) and its reasons in
   the editor's language. It may use only DynamicFields' tokens (`{headline}`, `{site}`, `{section}`, `{summary}`,
   `{author}`, `{date}`) and no words of any language, since one template serves Arabic and English pages. Each
   template is checked (no unknown token, no words, at most 300 characters, the title names `{headline}`); one repair
   round, then a template that still fails is left out.
3. The result has a `seoDefaults` patch (`{ kind, kindVersion, culture, templates: [{ template, current, value }] }`)
   with the templates that differ from the builder's.
4. Nothing is saved: the editor uses each proposal in the builder, then saves and publishes the field there.

A post's own SEO values are still proposed by `POST /seo/optimize` (above).

Live messages:

| Message | Payload | |
| --- | --- | --- |
| `ai.chunk` | `{ jobId, seq, text }` | sent every `Ai:ChunkIntervalMs` |
| `ai.done` | `{ jobId, status }` | |
| `ai.failed` | `{ jobId, error }` | |

`seq` is the chunk's number within its job. It travels in the payload rather than as the topic sequence because
`user:{id}` is shared by every job, and the live channel drops a topic sequence it has already seen.

## Feedback, examples and the external teacher (phase A4)

**Feedback.** When an editor applies a SEO suggestion (with what they saved) or dismisses it, the panel reports it.
The server records the draft, the final values, the disposition (`accepted`, `edited`, `rejected`, decided by comparing
the normalized values), the language, a hash and a short redacted summary of the input, what served it and whether it
was external, and the tenant's **training consent as it was at that moment**. Nothing is recorded when the tenant turned
*Learn from feedback* off. A suggestion is recorded once; records expire after `Ai:FeedbackRetentionDays`.

**Few-shot.** The SEO prompt gets up to `Ai:FewShotExamples` of the tenant's own accepted or edited pairs (never
rejected ones, never another tenant's), the ones sharing the most words with the post.

**Escalation.** Only under the tenant's own policy and permission, and never silently:
- *Deep review* (`ai.escalate`) runs the job on the external provider of the capability's policy. It needs policy
  `Local then external` or `External`, the local-only lock **off**, a provider with a key, a region the tenant allows,
  and budget left. Otherwise it is refused (403), never served locally instead.
- Under `Local then external`, a local answer that still fails validation after its repair round is retried once
  externally, only when the user holds `ai.escalate` and the same conditions hold. The result says `escalated`,
  `external` and a note; if the external try fails, the local answer is kept with a note.
- The local-only lock always wins.

**Redaction.** Everything sent to an external provider passes `RedactingChatClient` first: e-mails, URLs' user info
and secret parameters, API keys, bearer tokens, JWTs, IBANs and long digit runs are replaced by placeholders.

**Residency.** The tenant lists the regions an external provider may be in (*Settings*); a provider outside the list,
or without a region when a list is set, is refused. An empty list allows any.

**Azure OpenAI.** An `azure-openai` provider has the resource's endpoint (`https://<resource>.openai.azure.com`, a
trailing `/openai` is accepted), a deployment name as its chat model (and optionally one for structured answers), and an
API version (`apiVersion`, default `2024-10-21`; it must support `json_schema` structured output). Calls go to
`{endpoint}/openai/deployments/{deployment}/chat/completions?api-version=...` with the key in the `api-key` header. The
key is stored like the others: encrypted, write-only, only its last 4 characters shown, and `POST /providers/{id}/test`
makes a tiny call. Same rules as every external provider: lock, policy, `ai.escalate`, region, budget and redaction.
Migration `AzureApiVersion` adds the column (null for the other kinds).

**Providers and cost.** `openai` (`max_completion_tokens`) and `openai-compatible` (`max_tokens`) speak the chat
completions wire format directly (no vendor SDK, so the module still unloads). A provider can carry a price per million
input and output tokens and a currency; each external call is metered with its cost, and the usage page shows
escalations, the cost per line and the month's external cost per currency (calls with no price are counted apart).

**Settings fields.** `learnFromFeedback` (default on), `trainingConsent` (`none`: prompts only, `ownAdapter`,
`contribute`; not allowed while learning is off), `allowedRegions`.

**Migration.** `FeedbackAndEscalation` (all four engines): the `feedback` table, provider prices and currency, usage
cost, currency and trigger, and the three settings columns.

**Tests.** Escalation is refused under the lock, without the permission, under `Off`/`Local`, with no key, in a
foreign region and over budget; no feedback is recorded when learning is off; the OpenAI adapter and the redaction
run against a local fake server with test keys only (no real provider is ever called); the module still unloads.

## Behavior and shortcuts (phase A5)

The Assistant panel shows a row of **shortcut chips** (Optimize SEO, Write, Rephrase, Explain / fix, Suggest styling, Deep review)
ordered for the person's desk. Choosing a chip runs the same action as its button.

**What orders the chips** (`GET /shortcuts/next`), all of it the caller's own:
- **The desk.** From Shifts, as the caller: the role in the running shift they are on (`GET /api/shifts/mine`), whether it leads the
  shift, the shift's Organization unit, and the role's name as that unit defines it (`GET /api/shifts/roles/effective?unitId=`,
  best effort: the key alone is enough). The library matches words of the role's key and name (`sub-editor`, `reporter`,
  `layout-designer`, `desk-chief`, Arabic names too), so a tenant's own role keys work with no configuration. Off shift, or without
  Shifts, the chips are the library's defaults.
- **The view.** The mobile and AMP views favor "Suggest styling".
- **Their own recent use**, only while tracking is active for them: chips they used in the last `Ai:ShortcutRecentDays` days,
  and the views they work in. Never another person's behavior.
- **What is allowed.** A capability whose policy is `Off` hides its chips; Deep review needs `ai.escalate` and an allowed external
  route.

**Behavior events** are opt-in and as small as they can be:
- Types are a closed list: `view-switched` (with the view), `selection-changed` (no detail: which part is never recorded),
  `shortcut-used` (with the chip's id), `saved` and `published` (the studio's saves and publishes, a republish too, through
  its `IStudioCommits`; Platform 1.0.0-preview.22; an unpublish is not recorded). No text, title, id or content is stored: the
  row holds the type, one token from a closed list, the post kind, the user and the time. Anything else is refused (400).
- **On by default.** A tenant that never saved its AI settings records; the tenant can switch tracking off (*Settings*,
  `trackBehavior`), and each person can opt out on `/ai/privacy`, which also lists exactly what is stored about them and deletes
  it. Opting out, or the tenant turning tracking off, deletes the stored events at once. With tracking off for a user the panel
  sends nothing, and the server stores nothing. A tenant that saved its settings before this default changed keeps the value it
  saved (off, unless an admin turned it on): only the default changed, no stored setting was rewritten.
- **Kept `Ai:BehaviorRetentionDays` (90)**, counted from each event's time, so a shorter setting also applies to events already
  stored. Expired events are no longer read, are purged on every recording, and the **purge job** (a hosted service) deletes
  them in every tenant every `Ai:BehaviorPurgeIntervalMinutes` (360), so they expire even where nobody records any more.
- **Who sees them.** The person themself (`/ai/privacy`), and their **managers** (`/ai/team`): whoever holds `ai.behavior.team`
  on a unit sees the current members of that unit and of every unit below it (a Department's manager sees its Sections); a
  tenant-wide grant sees everyone. The server works the team out on every call: the scopes of the caller's grants, then
  Organization's local read API as the caller (`GET /api/organization/local/units` and `/units/{id}/members`, which needs
  `org.read` on the unit; the Manager position has it). Ended or future memberships do not count; a unit whose members the
  caller may not read adds nobody; without Organization the team view answers 503, never "everyone". The caller is left out
  (their own events are on `/ai/privacy`). A manager sees a member's events as the member does. No report or export.
  **To give managers the view**, add `ai.behavior.team` to the Manager position of the tenant's org (Organization's positions;
  existing orgs' positions are not changed by this module).
- **Where events come from.** The studio's handle (`IStudioHandle`) raises one `Changed` event; the panel compares the view and
  the selection to the last ones and reports a change. The studio has no saved or published event yet, so those two types exist
  but nothing sends them (see below), and events are seen only while the Assistant panel is open.

**Migration.** `BehaviorEvents` (all four engines): `behavior_events`, `behavior_preferences` and the `TrackBehavior` setting.

**Tests.** Tracking is on for a tenant that never saved settings, and a saved "off" stays off; no event is stored while the
tenant has tracking off or the user opted out; opting out and turning tracking off delete what was stored; events expire and
are purged, also those stored under a longer retention, and the purge touches only its tenant; a manager sees the members of
their units and sub-units (not a sibling or parent unit, not ended or future memberships), reads a member's events, and is
refused for anyone else, without a unit grant, or past the retention; an event that could carry text is refused and the stored shape
has no free-text field; a user reads and deletes only their own events; the chips differ for a sub-editor, a layout designer and a
reporter, and without a desk they are the defaults; recent use counts only for the person themself and only while tracking is
active; the module still unloads.

## Evaluation and fine-tuning, opt-in (phase A6)

A tenant with enough editor feedback can get its **own fine-tuned adapter** for SEO. Module.Ai exports the data, keeps the
adapter registry, runs the promotion gate, rolls the adapter out to a share of users and rolls it back; the training itself is a
separate tool. The contract with it is [docs/training-interface.md](docs/training-interface.md).

**Consent first.** `trainingConsent` is `none` by default: feedback then only feeds the tenant's own few-shot examples, and
exporting is refused (403). `ownAdapter` allows datasets and an adapter that serves only this tenant; `contribute` also allows a
`contribute` dataset. A record enters a dataset only if its **consent snapshot** (when the editor decided) reaches the dataset's
level; the consent the tenant has *now* must also allow it. Lowering the consent deletes the datasets above the new level and
switches the adapter off at once. The local-only lock is untouched: an adapter is a local model, and an external route is never
changed to one.

**Datasets** (`POST /training/datasets`, `ai.configure`) are versioned and immutable (a new export is a new version; nothing in
one can change). Filters: cultures, post kind, dates, dispositions (accepted and edited by default), external drafts (out by
default). Left out and counted in the manifest: expired, no consent, external, rejected, filtered, **sensitive** (a record whose
text the redaction rules would touch: an e-mail, a number, a key, a token, so it is dropped whole), duplicates (the same input:
the newest wins), over the limit, and **post gone** (the post was deleted, or the exporting admin may not read it).
A line holds the culture, the post kind, the input summary, the kept values, the draft when it was edited and the disposition:
no user, job, post, tenant or time. **The whole text** (format `modularblazor.ai.dataset/2`): each record keeps the post's id
(not its text), and the export reads the post again from Content as the exporting admin. While its title and texts still hash
to what the model saw, the line also carries `title` and `texts`, cleaned and cut exactly as the SEO prompt cuts them
(`Ai:MaxContextChars`). A post changed since, an older record without a post id, whole text the redaction rules would touch,
and pairs past `Ai:Training:MaxDatasetChars` keep the summary; the manifest counts each (`inputs`). Content unreachable: 503,
nothing is exported. The manifest carries the SHA-256 of the pairs. Fewer pairs than
`Ai:Training:MinPairs` (2,000) save nothing. Older versions beyond `Ai:Training:KeepDatasetVersions` are deleted unless an
adapter uses them.

**Adapters, eval and the gate.** The trainer registers its adapter as a `candidate` (`POST /training/adapters`, `ai.train`) under
its own Ollama model name, then reports two runs of the fixed eval set (`eval/Ai.Eval --report <file> --role baseline|candidate`):
the model being replaced and the adapter. `POST /training/adapters/{id}/promote` (`ai.configure`) promotes it **only if the gate
passes**, in every culture, on the same set: schema and length pass rates not below the baseline's, keyword F1 at least 0.03
above it, p95 latency at most 1.5 times it, 30+ posts per culture. Otherwise 409 with the reasons, and it stays a candidate.

**Rollout and rollback.** A promoted adapter serves 10 % of the tenant's users (sticky per user: a hash of tenant, user and
adapter), widened to 50 and 100 % by `POST /training/adapters/{id}/rollout`; the others keep the model it replaced.
`POST /training/rollback/seo` is **one action**: the adapter is retired and the capability serves the previous model name again
(the previous adapter at 100 %, or the base model).

**Shared adapters.** Tenants whose consent is `contribute` can share one adapter trained on all their contribute datasets
together. The operator's tool (`prepare-shared`) reads each tenant's newest contribute dataset with that tenant's own token and
registers the candidate in **each** contributing tenant (`register-shared`) on that tenant's own dataset, with `sources`: the
SHA-256 content hashes of every contributing dataset (at least two). The module stores only those hashes, never a tenant name;
the training page shows "Shared (n organisations)". Each tenant runs its own gate, promotion, rollout and rollback. A shared
adapter is registered, promoted and **served only while the tenant's consent is `contribute`**: lowering it switches the shared
adapter off for that tenant at once. **Withdrawal:** lowering the consent also deletes the tenant's contribute datasets, so its
data leaves the next shared version at once. The tool's `sync-shared` finds the withdrawn source (consent no longer
`contribute`, or its dataset gone) and reports it to every other contributor (`POST /training/shared/withdrawals`): their shared
adapters trained on it keep serving until a deadline, `Ai:Training:SharedWithdrawalDays` (14) days later, so a version trained
without that data can pass the gate first. Past the deadline the adapter serves no one (the route's own model), and a candidate
with a deadline is not promoted. Detecting a withdrawal depends on the operator running `sync-shared`.

**The training tool** lives in [training/](training/README.md) (`ModularBlazor.Ai.Training`, a .NET command line plus the
QLoRA script). It prepares chat examples with the module's own SEO prompt, trains only with `--run`, inside the window and with
consent, writes the Ollama Modelfile, registers the candidate and posts the eval reports. It cannot promote.

**Window.** `Ai:Training:Window` (UTC, `01:00-05:00`) is when the trainer may use the serving GPU; `GET /training/status` says
whether it is open. Module.Ai starts no training run and pauses nothing.

**The training page** (`/ai/training`, linked from the consent setting on `/ai`) is the admin's side of it: the consent, the
window and, per capability, the pairs ready against `MinPairs` and what serves now; exporting a dataset with its filters
(languages, post kind, dates, accepted and edited, external answers) and reading its manifest (never its pairs: those are
the training tool's, `ai.train` only); the adapters the tool registered, each candidate's gate with its reasons, **Promote**
(enabled once the gate passed; the server checks it again), the rollout steps and **Roll back**. The training account
(`ai.train` without `ai.configure`) sees the same page without the buttons that change anything.

**Migration.** `TrainingAndAdapters` (all four engines): `training_datasets`, `adapters`, `eval_runs`. `tests/WebApi.Modules.Ai.MigrationTests`
applies every migration to real PostgreSQL 17, SQL Server 2022, MySQL 8.4 and Oracle Free 23 in Docker, runs the training flow there
through the handlers (an Arabic dataset well past Oracle's 2000-character limit that reads back hash-equal, the unique version,
a promotion, a refused candidate, a sticky rollout, rollback to the previous name, another tenant seeing nothing), then every
Down and every Up again, and checks each engine's snapshot against the model. Without Docker its database tests are skipped.

**Migration** `OracleLongTextAndEmptyRegions` (Oracle only, found by that harness): Oracle maps text without a length to
NVARCHAR2(2000), so a dataset's pairs and manifest, feedback values and page-format trees now use NCLOB (copied through a new
column, since Oracle cannot alter one to the other); and `ai_settings.AllowedRegions` takes NULL, because Oracle stores the
default '' (no region rule) as NULL and saving the settings failed there. The other engines have no such migration.

**Migration** `SharedAdapters` (all four engines): `ai_adapters` gains `Kind` (0 own, 1 shared), `Sources` (the comma-separated
source hashes; NCLOB on Oracle) and `RetireBy`. The harness stores a shared adapter with 40 sources and a withdrawal deadline in
another tenant and reads them back on each engine.

**Tests.** Records captured without consent are excluded (even after the tenant consents later), consent `none` exports nothing,
sensitive and duplicate records are left out, no identity is in a line, a dataset version never changes, another tenant's records
never enter; a failing or unevaluated candidate is not promoted, a passing one serves 10 % sticky per user, rollback restores the
previous model name (adapter, then base model), revoking consent switches the adapter off and deletes the datasets above the
level, an external route is never switched; the module still unloads.

## Settings (Host Modules page)

| Key | Default | |
| --- | --- | --- |
| `Ai:Ollama:Endpoint` | (empty) | the operator's Ollama, every tenant's default local model; empty: none |
| `Ai:Ollama:ChatModel` / `StructuredModel` | `qwen3:8b` / (chat model) | the structured model serves SEO (e.g. `qwen3:14b` on 16 GB+) |
| `Ai:Ollama:Parallel` | `2` | model calls at a time (the GPU gate) |
| `Ai:ApiBaseUrl` | (empty) | the gateway, for the calls to Content, DynamicFields, Keywords, Media and Storage |
| `Ai:MaxQueuedJobs` | `50` | queued jobs before 503 |
| `Ai:JobRetentionMinutes` | `10` | how long a finished job (and its result) can be read |
| `Ai:ChunkIntervalMs` | `120` | how often streamed text is sent |
| `Ai:MaxContextChars` | `6000` | how much of the post the model reads |
| `Ai:CallTimeoutSeconds` | `180` | one job's time limit |
| `Ai:GroundingPassages` | `3` | related posts given to compose as context (0 to 5; 0: none) |
| `Ai:GroundingPassageChars` | `400` | characters of each passage |
| `Ai:KeywordVotePosts` | `5` | similar published posts that vote on keyword suggestions (0 to 10; 0: no votes) |
| `Ai:FeedbackRetentionDays` | `365` | how long a feedback record is kept (purged on the way); the tenant can also delete them all |
| `Ai:BehaviorRetentionDays` | `90` | how long a behavior event is kept, from its time (purged on the way and by the purge job; 0: until deleted) |
| `Ai:BehaviorPurgeIntervalMinutes` | `360` | how often the purge job removes every tenant's expired behavior events |
| `Ai:BehaviorBatchSize` | `20` | the most events one `POST /behavior` carries |
| `Ai:ShortcutCount` / `ShortcutRecentDays` | `4` / `30` | chips shown, and how far back a person's own use counts |
| `Ai:Training:Capabilities` | `["seo"]` | the capabilities that can be exported and tuned (A6) |
| `Ai:Training:MinPairs` / `MaxPairs` | `2000` / `20000` | the fewest and most pairs in a dataset |
| `Ai:Training:MaxDatasetChars` | `32000000` | the most text one dataset holds; past it the remaining pairs keep their summary (0: no limit) |
| `Ai:Training:KeepDatasetVersions` | `3` | dataset versions kept per capability (older ones no adapter uses are deleted; 0: all) |
| `Ai:Training:Window` | `01:00-05:00` | the off-hours window (UTC) the trainer may use the serving GPU in; empty: never |
| `Ai:Training:InitialRolloutPercent` | `10` | the share of users a promoted adapter serves first (10, 50 or 100) |
| `Ai:Training:SharedWithdrawalDays` | `14` | how long a shared adapter keeps serving the other contributors after one withdraws (0: it stops at once) |
| `Ai:Training:Gate:MinEvalPerCulture` / `MinKeywordF1Gain` / `MaxP95Ratio` | `30` / `0.03` / `1.5` | the promotion gate |
| `Ai:FewShotExamples` / `FewShotChars` / `FewShotCandidates` | `2` / `600` / `40` | accepted pairs put in a prompt, characters of each, newest kept pairs the best matches are picked from (0 examples: off) |

## Client

- **AI settings** (`/ai`, needs `ai.configure`):
  - the routing settings: the local-only lock, the external budget and each capability's mode and providers;
  - the providers: add, edit, test or delete, and set or remove an external provider's key;
  - this month's usage.
- **Assistant** dock panel in the Content Designer studio, for the open post (needs `ai.use`):
  - press Optimize SEO; the language is the post's (the app's default language), not the editor's UI language;
  - the model's text streams in; if a chunk is missed or the connection drops, the panel catches up, and it polls
    while the live channel is down;
  - the proposal is shown as a diff of current and proposed values;
  - each suggested keyword name is shown with the concepts Keywords matched to it. The editor ticks the ones to add;
    only exact matches start ticked. A name with no concept says the picker can add it. Without Keywords, the names
    are shown as hints;
  - **Apply** checks that the post has not changed since the suggestion was made (else it offers to run it again),
    then opens DynamicFields' `edit-content` dialog on the post's root, group `seo`, with the proposal filled in. The
    editor changes what they like and chooses keywords, files and categories with their lookups there. The ticked
    concepts are already added to the Keyword value. The form's Keywords picker gets the names as `suggestions`
    (chips: a click searches and matches; "Add as a new concept" when nothing matches). This needs a DynamicFields
    with the `suggestions` parameter of `edit-content`; an older one ignores it. The dialog's
    Save is saved with Content's `PUT /api/content/posts/{id}/root` at the suggestion's version; a 409 offers a re-run.
    The studio picks the change up like any edit from outside. Apply needs the DynamicFields module;
  - Copy values puts the proposal and the keyword names on the clipboard;
  - **Write text**: select a text block or a property in the studio; the panel lists its text value (a picker when there
    are several), a style (clearer, shorter, longer, formal, simpler, headline, lead) and an optional instruction.
    **Write** or **Rephrase** streams the text; **Stop** cancels. The proposal can be edited, shows a character count
    against the limit, and **Apply** saves it through Content (a 409 offers a re-run). **Discard** drops it;
  - **Problems and warnings** of the open view, from the studio, kept apart. **Explain / fix** explains them and offers a
    fix for each (select the marked part, apply a layout fix, review a rewrite); **Suggest styling** proposes theme
    tokens. Applying a layout is one Undo step in the studio.
  Without the post open in the studio, these sections ask to open it there.

Texts are in English and Arabic (`src/Module.Ai/i18n/ar.json`).

## Building

```bash
dotnet build
dotnet test
```

The platform packages come from the soft-square-net GitHub Packages feed, which needs a token to restore even though
the packages are public: create a personal access token (classic) with `read:packages` and put it in the environment
as `GITHUB_PACKAGES_TOKEN` (`NuGet.Config` reads it). The platform version is pinned once, in `global.json`.

From a checkout of [ModularBlazor.Platform](https://github.com/soft-square-net/ModularBlazor.Platform), add a
migration for every database provider after a model change:

```powershell
./src/WebApi/scripts/Add-Migration.ps1 -Project <this repo>/src/WebApi.Modules.Ai.Infrastructure -Name <Name> `
    -MigrationsDir Data/Migrations -Namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Data.Migrations
```

After an endpoint change, export the OpenAPI document again. The next build of `WebApi.Modules.Ai.Client`
regenerates the typed client from it; commit both:

```powershell
./src/WebApi/scripts/Export-ModuleOpenApi.ps1 -Project <this repo>/src/WebApi.Modules.Ai.Web -ModuleId ai `
    -Output <this repo>/src/openapi/ai.json
```

## Installing

The server part is the build output of `WebApi.Modules.Ai.Web` (`bin/<Configuration>/net10.0`: every layer, plus the
private Mediator, Ardalis.Result, Microsoft.Extensions.AI and OllamaSharp). To install it:
1. Zip the output and upload it on the client's Host Modules page (`/host-modules`, as a platform admin).
2. Activate it: the tenant migrations run per tenant, and the routes are mapped under `/api/ai`.
3. Set `Ai:Ollama:Endpoint` and `Ai:ApiBaseUrl`.

The client parts are uploaded on the Client Modules page (`/client-modules`), the API client first:
1. `soft.square.net.WebApi.Modules.Ai.Client.dll`;
2. `soft.square.net.Module.Ai.dll`.

The playground builds them into `playground/out/`.

Deployment notes:
- **Data Protection.** API keys are encrypted with the host's Data Protection, with the tenant id as part of the
  purpose. Every replica of the Ai pool must share one key ring; otherwise a key stored on one replica cannot be read
  on another, and the provider reports "no key".
- **One Ai replica per pool for now.** Jobs live in the memory of the replica that runs them. Route `/api/ai` to a
  single replica until jobs move to the distributed cache.
- **HTTP.** The module uses its own pooled handler (`ModuleHttp`), not `IHttpClientFactory`. The factory keeps each
  handler alive on a two-minute timer, and that timer would keep an unloaded module in memory.

## Developing

`playground/` is an Aspire AppHost: PostgreSQL, the identity service, one WebApi, the Blazor client and Ollama, with
this module in it. It builds the platform from a
[ModularBlazor.Platform](https://github.com/soft-square-net/ModularBlazor.Platform) checkout next to this repo
(`<workspace>/Platform`; another location: `--property:PlatformRoot=<path>/`). It uses the platform lab's ports
(identity 5090, API 5080, client 5070), so stop the lab and any other playground first.

```bash
dotnet run --project playground --launch-profile dev
```

| Profile | What it does |
| --- | --- |
| `dev` (default) | The WebApi loads the module and its client parts straight from their build output; rebuild and restart `webapi` in the dashboard |
| `install` | The platform starts without the module; upload `playground/out/ai.zip` on http://localhost:5070/host-modules and activate it, then the two dlls in `playground/out/client/` on http://localhost:5070/client-modules |

Ollama runs as a container: its models are kept in the volume `ai-playground-ollama`, and it uses the GPU when Docker
has one. Pull the models once:

```powershell
docker exec <ollama container> ollama pull qwen3:8b
```

To use an Ollama you already run, set `Playground:OllamaEndpoint` (e.g. `http://localhost:11434`) instead. On a small
GPU (6-8 GB), set `Playground:ChatModel=qwen3:4b` and pull that model instead.

In `dev`, the playground also loads the modules the assistant works with, each from a Debug build of its checkout next
to this repo (`../Module.<Name>`) or from `Playground:<Name>=<path>`: DynamicFields (post kinds, their `seo` group and
the edit-content dialog Apply opens), Content (the posts), Keywords (the keyword picker), ContentDesigner (the studio,
whose dock shows the Assistant panel) and Organization. A module that is not built is skipped with a note, and
`acme-admin@modular.local` gets each loaded module's permissions. To try SEO: install the starter library on
http://localhost:5070/dynamicfields, add an edition and a category on http://localhost:5070/contents/taxonomy, create
a post on http://localhost:5070/contents, and open it in the studio (`/contentdesigner/studio/<post id>`), Assistant tab.

In Development the platform seeds the tenants `acme` and `globex`. The playground grants permissions in `acme` to two
dev accounts:
- `acme-admin@modular.local` gets `ai.*` (and the loaded modules' permissions);
- `editor@modular.local` gets `ai.use`.

Their passwords are in the platform's `WebApi.Identity.Server/appsettings.Development.json`. The API is browsable at
http://localhost:5080/scalar. Data stays in the Docker volumes `ai-playground-data` and `ai-playground-ollama`, and in
`playground/.data`.

## Not in this version

- **Saved and published events.** `IStudioHandle` has no event for them (only `Changed`), so nothing sends those two behavior
  types yet. They need a studio event contract in the platform, proposed separately.
- **Aggregate behavior reports and exports**, and any use of behavior beyond a person's own chips and their managers' team view.
- **A training run.** The tool (`training/`, below) is written but has never trained: no run on any GPU yet.
- **Automatic withdrawal reports.** A shared adapter's other contributors learn of a withdrawal only when the operator runs
  `sync-shared`; the module does not push it across tenants by itself.
- **The post's values before the suggestion.** A pair's prompt shows no current values (`{}`): what the post had before the
  editor applied the suggestion is not kept, and the post read again already holds the applied values.
- **Search S2 grounding** needs a Search that has `similar-text`; an older Search is served by the S1 stand-in.
- **Votes need tagged posts.** A tenant with few published posts that carry Keyword values gets few or no votes (the
  answer is then the model's alone).
- **Analysis of unsaved studio state.** The model sees the saved design of the view; a part that exists only in the
  studio's unsaved edits is refused by the studio when applied.
- **Keywords applied for you.** Matches are offered, never chosen: the editor ticks them or uses the picker, and
  saves. New concepts are only created by a person, in the Keywords picker or its create-concept dialog.
- **Image captioning.** File descriptions are translated or drafted from texts and context; a vision model reading
  the picture itself comes later.
- **Suggestions for a translation.** The SEO is written in the post's own language only.
- **Layout and placement suggestions.** They need a studio contract in the platform (plan C1). Page formats are
  created as DynamicFields display drafts (above); choosing a format per reader comes with the Personalized
  Formatter's later phases.
- **Answer caching and OpenTelemetry on model calls.** Both are left out until they are shown not to keep an unloaded
  module in memory.

## Branches

Trunk-based: `main` always builds an installable module; short-lived `feat/...` and `fix/...` branches; a release is
a tag such as `v1.2.0`.
