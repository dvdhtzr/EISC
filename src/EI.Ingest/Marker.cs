namespace EI.Ingest;

// Signed government-document bundle import. Offline only.
// The running appliance never fetches; an operator-side tool produces a
// signed .eibundle that POST /admin/corpus/import verifies and installs.
public static class Marker { }
