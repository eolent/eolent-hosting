# AGENTS.md

Guidance for AI coding agents (and humans) working in this repository. It will hold an application built on [Eolent](https://github.com/eolent/eolent). The specification and the architecture decisions (ADRs) of Eolent live in that repository; **when this repository and the specification disagree, the specification wins.**

- **Status:** documents only. The code is generated from the Eolent template after the documents are merged.
- **Scope:** one team running its own Eolent applications on one server. Read [docs/modules.md](docs/modules.md) first; a feature outside that scope does not belong here.
- **Order of work:** requirements (`docs/prd/`), then data design (`docs/erd/`), then code, then tests that name the requirement they check.
- **Never write** the name of a client, a private host, an internal address or a private plan. The "Leak check" fails a pull request that does. Requirement ids must not start with `O` or `P`.
- **Komodo** is GPL-3.0. Call its HTTP API only; never copy its code or its client types.
- Sign off commits (`git commit -s`).
