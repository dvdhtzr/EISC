# Guides and video walkthroughs

| Guide | For |
| --- | --- |
| [Staff guide](EISC_Staff_Guide.pdf) | Coordinators, evaluators, supervisors, billers and administrators |
| [Agency overview](EISC_Buyers_Guide.pdf) | People deciding whether EISC fits their agency |
| [Reviewer guide](EISC_Reviewers_Guide.pdf) | Privacy, security, audit and compliance reviewers |

Each guide has a narrated video. The videos are too large for the repository. All
screenshots and recordings use the synthetic DEMO-001 case.

## Rebuild a guide

The text is in `source/*.html`. This writes the PDFs and reports pages that are too long:

```
npm ci --prefix tests/interactive
node docs/guides/source/build.mjs [staff buyers reviewers]
```

## Record the videos

Requires the .NET SDK, Node.js, PostgreSQL, and Microsoft Edge.
Build `src/EI.sln` and `web` first, run `dotnet tool restore`, and run `npm ci` in
`tests/interactive` and in `docs/guides/walkthrough`. Then:

```
node docs/guides/walkthrough/record.mjs <output folder> [staff buyers reviewers] [--rehearse]
```

The recorder makes its own temporary PostgreSQL cluster on a free port and removes it
at the end. It never opens an installed PostgreSQL service, `eisc` or `eisc_demo`.
`EISC_GUIDES_HEADED=1` shows the browser.

| File in `walkthrough` | Purpose |
| --- | --- |
| `script.json` | What the narrator says |
| `scenes.mjs`, `stage.mjs` | What happens on screen, pointer and highlights |
| `environment.mjs`, `company.mjs` | Temporary database, service and synthetic people |
| `narrate.py` | Speaks the script offline (Kokoro, voice `af_heart`) and writes `durations.json` |
| `cards.mjs`, `assemble.py` | Title cards, captions and the final MP4 files |
| `stills.mjs` | Screenshots for the guides |

After changing `script.json`, run `narrate.py` before recording, because each scene waits
for its narration. Browser and other settings are at the top of each file.

The fonts are Lora, DM Sans and DM Mono, under the SIL Open Font License.
