# Generic EI review harness

`ei_review_harness.py` is a data-driven runner and evaluator for the supplied
`EI_25_Inputs.json` and `EI_25_Answer_Key.json` suite.

The runner sends one case at a time to a local Ollama endpoint. It sends only
the shared instructions, glossary, and selected case. The answer key and review
guide are never included in model context.

## Prepare prompts without calling a model

```powershell
python ei_review_harness.py run `
  --inputs EI_25_Inputs.json `
  --output .\runs\EI-25-dry-run `
  --dry-run
```

## Run all cases against local Ollama

```powershell
python ei_review_harness.py run `
  --inputs EI_25_Inputs.json `
  --output .\runs\EI-25-qwen `
  --model qwen2.5-coder:14b
```

Add `--second-pass` to send each initial response through a second generic
verifier. The verifier receives the original case and initial response, but
never receives the answer key:

```powershell
python ei_review_harness.py run `
  --inputs EI_25_Inputs.json `
  --output .\runs\EI-25-qwen-second-pass `
  --model qwen2.5-coder:14b `
  --second-pass
```

Each response record retains `initial_response`, `revised_response`, both raw
model outputs, and second-pass timing/status. The evaluator scores the revised
response and reports the initial field score for comparison.

The runner applies a generic acceptance gate to the revised response. It checks
the case ID, exact answer-field set, evidence-ID types and validity, and the
required draft and next-action strings. If a revised response fails that gate
while the initial response passes, the initial response is selected and the
record explains why. The gate never consults the answer key and cannot detect a
semantically wrong but well-formed calculation.

The runner is resumable. Existing case responses are skipped; use `--rerun` to
replace them. It writes `responses.json`, `run_metadata.json`, and one prompt
file per case. The default endpoint is `http://127.0.0.1:11434` and can be
changed with `--endpoint`.

## Evaluate responses

```powershell
python ei_review_harness.py evaluate `
  --inputs EI_25_Inputs.json `
  --answer-key EI_25_Answer_Key.json `
  --responses .\runs\EI-25-qwen\responses.json `
  --output .\runs\EI-25-qwen\evaluation.json `
  --human-review .\runs\EI-25-qwen\human_review.json
```

`human_review.json` is optional and contains records like:

```json
[
  {
    "case_id": "EI-01",
    "status": "passed",
    "critical_error": false,
    "notes": "The draft distinguishes suspected scheduling conflict from proof."
  }
]
```

The evaluator scores the 100 typed answer fields, checks exact case structure,
validates minimum evidence coverage, and reports human review separately. It
does not treat evidence coverage as proof that the prose is correct.

## Design boundary

There is no case-specific branch in the runner or evaluator. Case semantics,
field names, expected values, evidence requirements, and critical-error text
come from the JSON data files. The answer key is an evaluation oracle, not a
prompt input. Human review remains explicit because prose quality and critical
errors cannot be reduced safely to generic JSON equality.
