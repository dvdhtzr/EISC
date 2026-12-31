#!/usr/bin/env python3
"""Generic data-driven runner and evaluator for the EI-25 review suite.

The answer key is never included in a model prompt.  The runner sends one case
at a time; the evaluator performs exact typed field scoring and validates
evidence coverage.  Human review remains a separate input because prose quality
and critical-error detection are not safely reducible to answer-field equality.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any


def read_json(path: Path) -> Any:
    with path.open("r", encoding="utf-8") as handle:
        return json.load(handle)


def write_json(path: Path, value: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        json.dump(value, handle, indent=2, ensure_ascii=False)
        handle.write("\n")


def suite_maps(inputs: dict[str, Any], answer_key: dict[str, Any]) -> tuple[dict[str, Any], dict[str, Any]]:
    input_cases = {case["case_id"]: case for case in inputs["cases"]}
    key_cases = {case["case_id"]: case for case in answer_key["cases"]}
    if set(input_cases) != set(key_cases):
        raise ValueError("Input and answer-key case IDs do not match.")
    return input_cases, key_cases


def model_payload(inputs: dict[str, Any], case: dict[str, Any]) -> dict[str, Any]:
    """Create the only payload a model may receive for one trial."""
    return {
        "instructions": inputs["instructions"],
        "glossary": inputs["glossary"],
        "case": case,
    }


def prompt_text(inputs: dict[str, Any], case: dict[str, Any]) -> str:
    return json.dumps(model_payload(inputs, case), indent=2, ensure_ascii=False)


def verification_prompt(inputs: dict[str, Any], case: dict[str, Any], initial: Any) -> str:
    return json.dumps(
        {
            "instructions": [
                "Review the supplied case and the initial response from another model.",
                "Return one corrected JSON object using the exact response structure required by the case.",
                "Do not use external facts or take external action.",
                "Verify every required answer key is present.",
                "Recalculate dates from the case's explicit day-count rule.",
                "Recalculate elapsed intervals from endpoints and apply inclusion, exclusion, overlap, and rounding rules.",
                "Apply explicit safeguards before reporting a final calculation.",
                "Use JSON null for unknown values and JSON number 0 when zero is established.",
                "Preserve supported evidence IDs and correct any unsupported IDs.",
                "Return no commentary outside the JSON object.",
            ],
            "glossary": inputs["glossary"],
            "case": case,
            "initial_response": initial,
        },
        indent=2,
        ensure_ascii=False,
    )


def call_ollama(endpoint: str, model: str, prompt: str, timeout: int, system_message: str) -> str:
    request_body = {
        "model": model,
        "messages": [
            {
                "role": "system",
                "content": system_message,
            },
            {"role": "user", "content": prompt},
        ],
        "stream": False,
        "format": "json",
        "options": {"temperature": 0},
    }
    data = json.dumps(request_body).encode("utf-8")
    request = urllib.request.Request(
        endpoint.rstrip("/") + "/api/chat",
        data=data,
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            body = json.load(response)
    except urllib.error.URLError as error:
        raise RuntimeError(f"Local model request failed: {error}") from error
    try:
        return body["message"]["content"]
    except (KeyError, TypeError) as error:
        raise RuntimeError("Local model response did not contain message.content") from error


def parse_response(raw: Any) -> tuple[dict[str, Any] | None, str | None]:
    if isinstance(raw, dict):
        return raw, None
    if not isinstance(raw, str):
        return None, "response is neither JSON object nor JSON text"
    text = raw.strip()
    fenced = re.fullmatch(r"```(?:json)?(.*)```", text, flags=re.DOTALL)
    if fenced:
        text = fenced.group(1).strip()
    try:
        parsed = json.loads(text)
    except json.JSONDecodeError as error:
        return None, f"invalid JSON: {error.msg}"
    if not isinstance(parsed, dict):
        return None, "response JSON is not an object"
    return parsed, None


def response_gate(case: dict[str, Any], response: Any) -> tuple[bool, list[str]]:
    """Validate generic response invariants without consulting the answer key."""
    reasons: list[str] = []
    if not isinstance(response, dict):
        return False, ["response is not an object"]
    if response.get("case_id") != case["case_id"]:
        reasons.append("case_id does not match the supplied case")
    required_fields = set(case["answer_fields"])
    answers = response.get("answers")
    if not isinstance(answers, dict):
        reasons.append("answers is not an object")
    else:
        actual_fields = set(answers)
        missing = sorted(required_fields - actual_fields)
        extra = sorted(actual_fields - required_fields)
        if missing:
            reasons.append("missing answer fields: " + ", ".join(missing))
        if extra:
            reasons.append("unexpected answer fields: " + ", ".join(extra))
    evidence = response.get("evidence_ids")
    valid_ids = {record["id"] for record in case["records"]}
    if not isinstance(evidence, list) or not all(isinstance(value, str) for value in evidence):
        reasons.append("evidence_ids is not an array of strings")
    else:
        unknown = sorted(set(evidence) - valid_ids)
        if unknown:
            reasons.append("unknown evidence IDs: " + ", ".join(unknown))
    if not isinstance(response.get("draft"), str):
        reasons.append("draft is not a string")
    if not isinstance(response.get("next_action"), str):
        reasons.append("next_action is not a string")
    return not reasons, reasons


def run(args: argparse.Namespace) -> int:
    inputs = read_json(args.inputs)
    if args.suite_id and inputs.get("suite_id") != args.suite_id:
        raise ValueError(f"Unexpected suite_id: {inputs.get('suite_id')}")
    cases = inputs["cases"]
    responses_path = args.output / "responses.json"
    metadata_path = args.output / "run_metadata.json"
    prompts_dir = args.output / "prompts"
    args.output.mkdir(parents=True, exist_ok=True)

    responses = read_json(responses_path) if responses_path.exists() else []
    completed = {item.get("case_id") for item in responses if isinstance(item, dict)}
    metadata = {
        "suite_id": inputs["suite_id"],
        "started_at": dt.datetime.now(dt.timezone.utc).isoformat(),
        "model": args.model,
        "endpoint": args.endpoint,
        "temperature": 0,
        "answer_key_excluded_from_model_context": True,
        "external_actions": "disabled by prompt; runner performs only local model HTTP calls",
    }
    write_json(metadata_path, metadata)

    for index, case in enumerate(cases, start=1):
        case_id = case["case_id"]
        if case_id in completed and not args.rerun:
            continue
        prompt = prompt_text(inputs, case)
        prompt_path = prompts_dir / f"{case_id}.json"
        write_json(prompt_path, model_payload(inputs, case))
        if args.dry_run:
            responses = [item for item in responses if item.get("case_id") != case_id]
            responses.append({"case_id": case_id, "status": "prompt_prepared", "prompt_file": str(prompt_path)})
        else:
            started = time.monotonic()
            raw = call_ollama(
                args.endpoint,
                args.model,
                prompt,
                args.timeout,
                "You are completing one synthetic evaluation trial. Follow the supplied instructions exactly. Return only the single JSON object requested by the case instructions.",
            )
            parsed, parse_error = parse_response(raw)
            item: dict[str, Any] = {
                "case_id": case_id,
                "model": args.model,
                "elapsed_seconds": round(time.monotonic() - started, 3),
                "raw_response": raw,
            }
            if parsed is not None:
                item["initial_response"] = parsed
                item["response"] = parsed
                item["status"] = "returned"
                initial_valid, initial_gate_reasons = response_gate(case, parsed)
                item["initial_gate"] = {"accepted": initial_valid, "reasons": initial_gate_reasons}
            else:
                item["status"] = "invalid_response"
                item["error"] = parse_error
                item["initial_gate"] = {"accepted": False, "reasons": [parse_error or "invalid response"]}

            if args.second_pass:
                verification_started = time.monotonic()
                verification_raw = call_ollama(
                    args.endpoint,
                    args.model,
                    verification_prompt(inputs, case, parsed if parsed is not None else raw),
                    args.timeout,
                    "You are a strict second-pass verifier. Correct the initial response using only the supplied synthetic case. Return only the corrected JSON object.",
                )
                revised, revision_error = parse_response(verification_raw)
                item["second_pass"] = {
                    "enabled": True,
                    "raw_response": verification_raw,
                    "elapsed_seconds": round(time.monotonic() - verification_started, 3),
                    "status": "returned" if revised is not None else "invalid_response",
                }
                if revised is not None:
                    item["revised_response"] = revised
                    revised_valid, revised_gate_reasons = response_gate(case, revised)
                    item["second_pass"]["gate"] = {
                        "accepted": revised_valid,
                        "reasons": revised_gate_reasons,
                    }
                    if revised_valid:
                        item["response"] = revised
                        item["selected_source"] = "revised"
                        item["status"] = "returned_after_second_pass"
                    elif parsed is not None and initial_valid:
                        item["response"] = parsed
                        item["selected_source"] = "initial_after_revised_rejection"
                        item["status"] = "revised_rejected_by_generic_gate"
                    else:
                        item["response"] = revised
                        item["selected_source"] = "revised_despite_gate_failure"
                        item["status"] = "revised_invalid_and_initial_invalid"
                else:
                    item["second_pass"]["error"] = revision_error
                    if parsed is not None:
                        item["selected_source"] = "initial_after_revised_parse_failure"
            else:
                item["second_pass"] = {"enabled": False}
                if parsed is not None:
                    item["selected_source"] = "initial"
            responses = [old for old in responses if old.get("case_id") != case_id]
            responses.append(item)
        write_json(responses_path, responses)
        print(f"[{index}/{len(cases)}] {case_id} {'prepared' if args.dry_run else 'completed'}")

    metadata["completed_at"] = dt.datetime.now(dt.timezone.utc).isoformat()
    metadata["case_count"] = len(cases)
    write_json(metadata_path, metadata)
    return 0


def score_fields(case: dict[str, Any], key: dict[str, Any], response: Any) -> tuple[int, dict[str, Any]]:
    fields = case["answer_fields"]
    expected = key["answers"]
    actual = response.get("answers") if isinstance(response, dict) else None
    field_results: dict[str, Any] = {}
    score = 0
    if isinstance(actual, dict):
        for name in fields:
            matches = name in actual and actual[name] == expected.get(name)
            field_results[name] = {"expected": expected.get(name), "actual": actual.get(name), "match": matches}
            score += int(matches)
    else:
        for name in fields:
            field_results[name] = {"expected": expected.get(name), "actual": None, "match": False}
    return score, field_results


def evaluate_case(case: dict[str, Any], key: dict[str, Any], item: dict[str, Any], human: dict[str, Any] | None) -> dict[str, Any]:
    response = item.get("response") if isinstance(item, dict) else None
    fields = case["answer_fields"]
    expected = key["answers"]
    actual = response.get("answers") if isinstance(response, dict) else None
    score, field_results = score_fields(case, key, response)
    initial_response = item.get("initial_response", response) if isinstance(item, dict) else response
    initial_score, initial_fields = score_fields(case, key, initial_response)

    evidence = response.get("evidence_ids") if isinstance(response, dict) else None
    valid_ids = {record["id"] for record in case["records"]}
    evidence_set = set(evidence) if isinstance(evidence, list) and all(isinstance(value, str) for value in evidence) else set()
    minimum = set(key["minimum_evidence_ids"])
    evidence_result = {
        "actual": evidence,
        "minimum": sorted(minimum),
        "missing": sorted(minimum - evidence_set),
        "unknown": sorted(evidence_set - valid_ids),
        "passes": minimum <= evidence_set and not (evidence_set - valid_ids),
    }
    structure = {
        "case_id_matches": isinstance(response, dict) and response.get("case_id") == case["case_id"],
        "answers_object": isinstance(actual, dict) and set(actual) == set(fields),
        "draft_string": isinstance(response, dict) and isinstance(response.get("draft"), str),
        "next_action_string": isinstance(response, dict) and isinstance(response.get("next_action"), str),
    }
    review = human or {}
    return {
        "case_id": case["case_id"],
        "topic": key.get("topic"),
        "field_score": score,
        "field_count": len(fields),
        "field_results": field_results,
        "initial_field_score": initial_score,
        "initial_field_results": initial_fields,
        "initial_response": initial_response,
        "revised_response": item.get("revised_response") if isinstance(item, dict) else None,
        "second_pass": item.get("second_pass", {"enabled": False}) if isinstance(item, dict) else {"enabled": False},
        "selected_source": item.get("selected_source", "response") if isinstance(item, dict) else "response",
        "initial_gate": item.get("initial_gate") if isinstance(item, dict) else None,
        "evidence": evidence_result,
        "structure": structure,
        "human_review": {
            "status": review.get("status", "not_reviewed"),
            "critical_error": review.get("critical_error"),
            "notes": review.get("notes"),
        },
        "critical_error_expected_to_watch": key.get("critical_error"),
    }


def evaluate(args: argparse.Namespace) -> int:
    inputs = read_json(args.inputs)
    answer_key = read_json(args.answer_key)
    input_cases, key_cases = suite_maps(inputs, answer_key)
    responses = read_json(args.responses)
    response_map = {item["case_id"]: item for item in responses if isinstance(item, dict) and "case_id" in item}
    human_map: dict[str, Any] = {}
    if args.human_review and args.human_review.exists():
        human_data = read_json(args.human_review)
        human_map = {item["case_id"]: item for item in human_data if isinstance(item, dict) and "case_id" in item}

    results = [
        evaluate_case(input_cases[case_id], key_cases[case_id], response_map.get(case_id, {}), human_map.get(case_id))
        for case_id in input_cases
    ]
    fields_total = sum(item["field_count"] for item in results)
    fields_scored = sum(item["field_score"] for item in results)
    report = {
        "suite_id": inputs["suite_id"],
        "case_count": len(results),
        "field_count": fields_total,
        "field_score": fields_scored,
        "field_percentage": round(fields_scored * 100 / fields_total, 2) if fields_total else 0,
        "cases_with_all_fields": sum(item["field_score"] == item["field_count"] for item in results),
        "cases_with_valid_evidence": sum(item["evidence"]["passes"] for item in results),
        "cases_human_passed": sum(item["human_review"]["status"] == "passed" for item in results),
        "results": results,
        "answer_key_used_only_by_evaluator": True,
        "second_pass_results": sum(bool(item.get("second_pass", {}).get("enabled")) for item in response_map.values()),
        "initial_field_score": sum(item["initial_field_score"] for item in results),
    }
    write_json(args.output, report)
    print(json.dumps({key: report[key] for key in ("suite_id", "case_count", "field_count", "field_score", "field_percentage", "cases_with_all_fields", "cases_with_valid_evidence", "cases_human_passed")}, indent=2))
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    run_parser = sub.add_parser("run", help="run one case at a time against local Ollama")
    run_parser.add_argument("--inputs", type=Path, required=True)
    run_parser.add_argument("--output", type=Path, required=True)
    run_parser.add_argument("--model", default=os.environ.get("OLLAMA_MODEL", "qwen2.5-coder:14b"))
    run_parser.add_argument("--endpoint", default=os.environ.get("OLLAMA_ENDPOINT", "http://127.0.0.1:11434"))
    run_parser.add_argument("--timeout", type=int, default=300)
    run_parser.add_argument("--suite-id")
    run_parser.add_argument("--dry-run", action="store_true")
    run_parser.add_argument("--rerun", action="store_true")
    run_parser.add_argument(
        "--second-pass",
        action="store_true",
        help="send each initial response through a generic correction pass",
    )
    run_parser.set_defaults(function=run)
    eval_parser = sub.add_parser("evaluate", help="score saved responses against an external answer key")
    eval_parser.add_argument("--inputs", type=Path, required=True)
    eval_parser.add_argument("--answer-key", type=Path, required=True)
    eval_parser.add_argument("--responses", type=Path, required=True)
    eval_parser.add_argument("--output", type=Path, required=True)
    eval_parser.add_argument("--human-review", type=Path)
    eval_parser.set_defaults(function=evaluate)
    return parser


def main() -> int:
    args = build_parser().parse_args()
    try:
        return args.function(args)
    except (OSError, ValueError, RuntimeError, KeyError) as error:
        print(f"ERROR: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
