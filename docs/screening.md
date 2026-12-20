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
