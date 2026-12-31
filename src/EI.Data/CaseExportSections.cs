namespace EI.Data;

/// <summary>
/// What a reviewer export holds, in reading order. eisc_case_export_records
/// returns these sections, and an acceptance test fails when a table of the
/// database is missing from all three lists.
/// </summary>
public static class CaseExportSections
{
    /// Section name and the table it comes from.
    public static readonly IReadOnlyDictionary<string, string> Included =
        new OrderedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["case"] = "case",
            ["person"] = "person",
            ["account"] = "user_account",
            ["identity_verification"] = "identity_verification",
            ["assignment"] = "assignment",
            ["emergency_access"] = "emergency_access_grant",
            ["referral_entry"] = "referral_entry",
            ["referral_entry_opening"] = "referral_entry_opening",
            ["referral_entry_review"] = "referral_entry_review",
            ["referral_admission"] = "referral_admission_evidence",
            ["referral_admission_receipt"] = "referral_admission_receipt",
            ["referral_identity_scope"] = "referral_identity_scope",
            ["referral_identity_review"] = "referral_identity_review",
            ["referral_exception"] = "referral_exception_report",
            ["referral_exception_review"] = "referral_exception_review",
            ["contact"] = "event",
            ["contact_signing_review"] = "papone_signing_review",
            ["task"] = "task",
            ["task_closing"] = "task_close_receipt",
            ["task_request"] = "stage_task_request",
            ["intake_milestone_review"] = "intake_milestone_review",
            ["intake_milestone_reconciliation"] = "intake_milestone_reconciliation",
            ["consent"] = "consent",
            ["decision_authority_review"] = "decision_authority_review",
            ["case_document"] = "case_document_evidence",
            ["case_document_receipt"] = "case_document_receipt",
            ["uploaded_document"] = "case_document_upload",
            ["document_opening"] = "document_opening",
            ["document_review"] = "document_review",
            ["document_request"] = "document_request",
            ["document_request_step"] = "document_request_step",
            ["browser_evidence_review"] = "browser_evidence_review",
            ["document_person"] = "document_person",
            ["assignment_check"] = "case_assignment_check",
            ["family_record"] = "family_record",
            ["name_correction"] = "child_name_correction",
            ["name_correction_review"] = "child_name_correction_review",
            ["evaluation_followup"] = "evaluation_followup_assignment",
            ["evaluation_followup_completion"] = "evaluation_followup_completion",
            ["evaluation_packet_requirement"] = "mde_packet_applicability",
            ["evaluation_packet_document"] = "mde_packet_intake",
            ["evaluation_packet_opening"] = "mde_packet_opening",
            ["evaluation_packet_review"] = "mde_packet_review",
            ["evaluation_team"] = "evaluation_team_record",
            ["evaluation_access"] = "evaluation_access_record",
            ["evaluation_family_choice"] = "evaluation_family_choice",
            ["evaluation_domain"] = "evaluation_domain_evidence",
            ["evaluation_source"] = "evaluation_source_evidence",
            ["evaluation_conclusion"] = "evaluation_team_conclusion",
            ["evaluation_packet_receipt"] = "evaluation_packet_receipt",
            ["evaluation_visit"] = "evaluation_visit",
            ["evaluation_visit_outcome"] = "evaluation_visit_outcome",
            ["evaluation_report_detail"] = "evaluation_report_detail",
            ["evaluation_submission_event"] = "evaluation_submission_event",
            ["evaluation_report_delivery"] = "evaluation_report_delivery",
            ["plan_change_request"] = "plan_change_request",
            ["plan_change_step"] = "plan_change_step",
            ["plan_change_official"] = "plan_change_official",
            ["plan_change_official_review"] = "plan_change_official_review",
            ["plan_change_effect"] = "plan_change_effect",
            ["plan_change_billing_flag"] = "plan_change_billing_flag",
            ["plan"] = "plan",
            ["authorization_entry"] = "authorization_entry",
            ["authorization_entry_review"] = "authorization_entry_review",
            ["consent_entry"] = "consent_entry",
            ["consent_entry_review"] = "consent_entry_review",
            ["early_offer"] = "early_offer",
            ["early_offer_end"] = "early_offer_end",
            ["plan_entry"] = "plan_entry",
            ["plan_entry_review"] = "plan_entry_review",
            ["plan_amendment"] = "ifsp_amendment",
            ["plan_review"] = "recurring_review",
            ["service"] = "service",
            ["authorization"] = "authorization",
            ["authorization_change_approval"] = "authorization_change_approval",
            ["authorization_change_receipt"] = "authorization_change_receipt",
            ["staffing_action"] = "staffing_action",
            ["staffing_preference"] = "staffing_preference",
            ["staffing_outreach"] = "staffing_outreach",
            ["staffing_timing"] = "staffing_timing_report",
            ["staffing_delivery"] = "staffing_delivery_report",
            ["staffing_review"] = "staffing_report_review",
            ["monthly_monitoring"] = "monthly_monitoring",
            ["coverage_proposal"] = "coordinator_coverage_proposal",
            ["temporary_coverage"] = "coordinator_temporary_coverage",
            ["temporary_coverage_end"] = "coordinator_temporary_coverage_revocation",
            ["delegated_report"] = "coordinator_delegated_work",
            ["delegated_report_handoff"] = "coordinator_delegated_work_handoff",
            ["delegated_followup"] = "coordinator_delegated_followup",
            ["delegated_followup_reconciliation"] = "coordinator_delegated_followup_reconciliation",
            ["reassignment"] = "coordinator_permanent_reassignment",
            ["stage_evidence"] = "case_stage_evidence",
            ["stage_evidence_review"] = "stage_evidence_review",
            ["transition_action"] = "review_transition_action",
            ["transition_closing"] = "transition_closure_evidence",
            ["case_completion"] = "case_completion_action",
            ["billing_line"] = "revenue_line",
            ["billing_revision"] = "revenue_revision",
            ["billing_evidence"] = "revenue_evidence",
            ["billing_payment"] = "revenue_payment",
            ["billing_request"] = "revenue_request",
            ["billing_units"] = "revenue_unit_consumption",
            ["earlier_billing_line"] = "billing_line",
            ["billing_policy"] = "policy_rule",
            ["policy_proposal"] = "policy_proposal",
            ["policy_proposal_decision"] = "policy_proposal_decision",
            ["draft_job"] = "draft_job",
            ["draft_decision"] = "draft_decision",
            ["document"] = "blob",
            ["earlier_export"] = "audit_export_receipt",
            ["audit_entry"] = "audit_event"
        };

    /// Tables about cases that a packet leaves out, and why. The manifest says so.
    public static readonly IReadOnlyDictionary<string, string> Excluded =
        new OrderedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["browser_mutation_pending"] = "Unfinished browser saves, which are not records yet.",
            ["event_request"] = "Repeat protection for contacts. The contacts are included.",
            ["task_close_event_claim"] = "Repeat protection for closed tasks. The closings are included.",
            ["workflow_job"] = "Background processing. Its results are included as records.",
            ["workflow_attempt"] = "Background processing. Its results are included as records.",
            ["workflow_result"] = "Background processing. Its results are included as records.",
            ["administrative_boundary_receipt"] = "Repeat protection for export requests. Earlier exports are included."
        };

    /// Tables that hold sign-in, installation or test data and no case records.
    public static readonly IReadOnlyList<string> NotCaseRecords =
    [
        "agency", "account_setup", "browser_auth_challenge", "browser_auth_throttle",
        "browser_session", "browser_totp_replay", "coordinator_coverage_principal",
        "mde_packet_principal", "database_profile", "synthetic_fixture"
    ];
}
