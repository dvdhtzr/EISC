# Clean logs and addresses

No invented child or parent name, child birth date or EI number reaches a log or a web address. This is the sixth and
last part of M27 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), from design page 17 (Security
architecture): "keep child data out of URLs, alerts and diagnostic logs".

## The scan

At the end of the browser walkthrough (`tests\interactive\Invoke-InteractiveAcceptance.ps1`) EISC reads every child
and parent name, child birth date and EI number from the walkthrough's databases. The signed-in database is read
right after its walkthrough, before the restore that takes it back to an earlier backup, so the people the walkthrough
entered are included. It then searches, ignoring case:

- the API log;
- every other `.log` and `.jsonl` file the run wrote, including the lifecycle audit file of the database scripts;
- what each walkthrough printed (`walkthrough-<part>.log` in the results folder);
- every address the browser requested or showed in its address bar (`addresses-<part>.txt`), including the API calls
  and their query strings.

The documents and backups hold these details by design and are not searched. A planted detail must be found first,
so the scan itself is checked. The run prints `M27_CLEAN_LOGS_PASS` with the number of details, files and addresses.
A match fails the run and names the file and the detail.

The walkthrough does not start the background worker, so no worker log is searched. The worker writes ids and counts
only.

## Web addresses

Addresses carry case ids such as `DEMO-001` or `CASE-D4684FBA9E96`, and ids of services, documents and claims. These
ids are made by EISC and say nothing about the child, so they stay. The scan confirms that no EI number, name or
birth date is part of any address. No page or request puts a name or a date of birth in a query string.

## File links

EISC has no expiring file links, and needs none today. Every document, export and packet is downloaded through a
request in the signed-in browser session. Each request is checked for the role and the case, audited, and answered
with `Cache-Control: no-store`. No file leaves the session through a link, because EISC sends nothing. An expiring,
scoped link is needed only if a file is someday handed to someone outside a session, such as a provider without a
login. That would be designed then, with its own audit.
