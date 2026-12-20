# Sanctions-list screening: the matching rule and the one-time check

The login page screens a person's name and an organisation's name against three lists, loaded locally from one directory: `eu.xml` (EU consolidated list, financial sanctions XML), `uk.xml` (UK Sanctions List XML), `sdn.csv`, `alt.csv`, `add.csv` (OFAC SDN). `tools/fetch-sanctions-lists.sh <directory>` downloads the UK and OFAC files; the EU download needs an EU Login, so that file is supplied by hand (or by an operator's own tokenised link in `EU_LIST_URL`). The loader refuses a directory in which a list is missing, is not the expected format (an HTML login page, for example) or has implausibly few entries.

## The matching rule (`SignUp/Screening/NameMatcher.cs`)

Names are normalised (lower case, accents and special letters folded, Cyrillic transliterated, punctuation dropped, legal forms such as "Ltd", "s.r.o.", "joint stock company" dropped) and their words sorted, so "PUTIN, Vladimir" equals "Vladimir Putin". The score is the larger of the edit similarity of the whole normalised names and the containment of a shorter name of at least two words in a longer one. Identical normalised words are an *exact* match; a score of 0.9 or more is a *possible* match. Everything below is not reported.

Known limit: transliteration variants that differ by more than one or two letters ("Poutine" for "Putin") score below the threshold, and are caught only when the list itself carries the variant as an alias (the lists usually do for well-known names). The rule is a pure function with its own tests; change the threshold and the tests together.

A possible match is a reason for a person to look, never a verdict. The report of the check shows, next to each hit, the listed countries and birth dates and the stated country.

## The one-time check of existing accounts (no network, no database)

An operator exports the accounts as a CSV with the header `label,name,organisation,country` (the label is the operator's own key, an empty organisation or `individual` means a person; an optional `region` column holds the region of Ukraine, and a Ukrainian account without it is sent to review) and runs, on the machine where the files are:

```bash
tools/fetch-sanctions-lists.sh ./lists                 # then put eu.xml into ./lists
dotnet EolentHosting.Login.dll --screen-file accounts.csv --lists ./lists --blocked deploy/login/blocked-countries.json
```

It prints one line per account, `OK` or `REVIEW` with every hit, and exits 0 (nothing to look at), 2 (some account to look at) or 1 (an error). The report holds personal data: read it in the terminal and delete the export afterwards. The command starts nothing else and opens no connection.

## Screening in the sign-up flow

Settings: `Login__ScreeningDirectory` (the directory of the five list files), `Login__ScreeningMaxAgeHours` (72: older lists count as not there), `Login__PrivacyFile` (the privacy notice shown at `/privacy`). **Sign-up stays closed** unless all three lists are loaded, plausible and fresh and the privacy notice is there (as it stays closed without a blocked list or terms).

- **At sign-up**, after the account is created and its facts are kept: the person's name is compared with persons and the organisation's name with organisations. Any possible match creates the account held fully (reason `screening_match`), opens one case per list entry and mails **no code**; the person sees the same "check your mail" page as everybody (no hint). The account has no applications yet.
- **When a list file changes** (a new version of the lists; looked at every minute), every account is checked again. An exact match holds the account fully (`screening_exact`: no sign-in, no deploys), a possible match holds only new deployments (`screening_review`); both open a case and the applications go on until a person decides. A case for an account and a list entry is opened once: a decision is never reopened.
- **A different country or birth date never clears a case.** The case shows the countries and birth dates the entry lists and whether it lists the account's stated country; the queue is ordered exact first, then the same country, then the highest score, then the oldest.
- **A person decides every case** (`--cases` and `--decide`, below). An undecided case stays open: it never becomes a refusal or a clearance by itself. Clearing the last case of an account releases the hold the screening set (never a hold for a blocked country); confirming holds the account fully (`screening_confirmed`) and keeps the data. Every decision is a record with the deciding person's name and the reason.
- **Gauges** on `/metrics`: `screening_open_cases` and `screening_oldest_open_case_seconds`. No counter or log line holds a name.

The queue, on the page's host (it reads and writes the page's database):

```bash
dotnet EolentHosting.Login.dll --cases
dotnet EolentHosting.Login.dll --decide <case id> clear|confirm --by "<name>" --note "<reason>"
```

`--cases` exits 2 while cases are open. The person who was held is not told by the page; they are contacted by e-mail by the person who decides.

## The records and their export

Everything the gate does is a record in `compliance_records` of the page's database: the sign-up, each acceptance (the exact text shown, the answers, the time, the address and its country, the verified identity), refused attempts (the reason, the stated country, the address; no name, no e-mail address), each screening (the version of the lists), each case, hold, release and decision (who decided and why), and each application of a changed blocked list. The table is append-only against the page: triggers in the database refuse an update, a delete and a truncate from the page's own role, so a fault or an attack in the page cannot change a record. The table's owner (the migration role, never the page's) can disable or drop those triggers, so this is a protection against the page, not against the owner. The records are kept five years from the entry (the attorney confirms the period); nothing deletes them before. Expiry after that is done by the owner, in one transaction that disables the trigger, deletes the rows older than the period, enables it again and writes a record of the purge (the period, the count and who ran it); the page has no purge of its own.

```bash
dotnet EolentHosting.Login.dll --export <user id>        # facts, hold, cases and every record about one account, as JSON
dotnet EolentHosting.Login.dll --export-unattached      # the records about nobody: refused attempts, list changes
```

The export holds personal data: it goes to the person who asked for it (an authority, or a customer's questionnaire) and is not kept elsewhere.

**What the page does not do:** it refuses sign-in only for a *fully* held account. Whoever runs applications (the Console and the operator) has to read the hold of an account, `signup_records.Hold`, to stop applications and to block new deployments; that is not part of the page.


## Switching the name screening off (temporary)

`Login__ScreeningEnabled=false` switches the screening of names off: sign-up then needs no lists, nobody is screened, and the rechecking pass has nothing to do. Everything else of the gate stays: the blocked-countries list (the stated country and region, and the country of the network address), the terms, the privacy notice and the two statements (the first one is the person's own declaration about sanctions lists). It is a temporary state for an operator who cannot get the lists yet; accounts created in it are screened by the normal pass once the lists are there and the setting is back to true (the default). Say so in the terms and the privacy notice: they must not claim a check that is not done.
