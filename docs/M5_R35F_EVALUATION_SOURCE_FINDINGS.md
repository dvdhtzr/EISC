# M5 R3.5F — source-specific evaluation findings

R3.5F records four distinct evidence classes against the exact current,
independently reviewed MDE report: family report, direct observation,
measurement, and qualified interpretation. Each class has an explicit
disposition (`verified`, `insufficient`, `conflicting`, or `not_assessed`),
an immutable reviewer finding, and optional structured detail. Measurements
require an explicit instrument and unit.

The trusted offline operator verifies the protected inspection copy against the
registered object before recording the finding. Exact replay returns the same
report identity; conflicting replay is rejected. A successor MDE report
invalidates the prior source-specific projection and returns all four classes
to `not_assessed` until independently reviewed again.

This increment does not infer a clinical conclusion, determine eligibility,
authorize a signature, authorize packet transfer, or distribute a document.
AI remains disabled and ordinary runtime cannot write source findings.
