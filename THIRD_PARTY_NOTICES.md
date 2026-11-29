# Third-party software notices

## Microsoft TSS.MSR / Microsoft.TSS

- **Package:** Microsoft.TSS 2.1.1
- **Source:** https://github.com/microsoft/TSS.MSR
- **License:** MIT; full notice in [third_party/MICROSOFT-TSS-LICENSE.txt](third_party/MICROSOFT-TSS-LICENSE.txt).
- **Use:** TPM 2.0 command marshalling and transport abstraction. Windows uses TBS. Linux uses Faranou's strict local TPM device transport; the package's LinuxTpmDevice is intentionally not used because it can fall back to a localhost simulator.
- **Security boundary:** this package is not itself a trust anchor. Hardware assurance comes only from the provisioned TPM 2.0 NV Extend index and successful read-back verification. The runtime never creates, undefines or resets the index.
- **Review note:** the upstream TSS.Net implementation is a legacy .NET Standard library. Keep it isolated behind IOfflineRevocationRollbackAnchor, pin the exact package version, run compatibility/security review on upgrades, and verify against physical TPM hardware before Production use.

## Progress KendoReact Free & Kendo Theme Default

- **Packages:** `@progress/kendo-react-grid` `17.0.0`, `@progress/kendo-react-intl` `17.0.0` (plus upstream KendoReact peer packages resolved in `ClientApp/package-lock.json`), and `@progress/kendo-theme-default` `14.10.1`.
- **Source:** https://www.telerik.com/kendo-react-ui/components/getting-started/free-vs-premium and https://github.com/telerik/kendo-themes
- **Copyright:** Copyright © 2026 Progress Software Corporation and/or its subsidiaries or affiliates. All rights reserved.
- **License:**
  - `@progress/kendo-theme-default` (`14.10.1`, `@progress/kendo-theme-core`, `@progress/kendo-theme-utils`) and `@progress/kendo-svg-icons` (`5.5.0`): **Apache-2.0**.
  - `@progress/kendo-react-grid` (`17.0.0`) and `@progress/kendo-react-intl` (`17.0.0`): **Progress Software Corporation KendoReact End User License Agreement** (`Rev. TMPLT18MAY2026DEVTOOLS04SEP2026`), **Section 3.11 (Freemium Products and Features)**. Free-tier components and non-diamond Grid features are permitted in commercial production without sign-up or a license key; provided `"AS IS"` without warranty, paid support, or IP indemnification (liability capped at USD $5 under Section 3.11.2.2).
- **Use & boundary (ADR D-050):** Isolated behind `ClientApp/src/components/kendo/FaranoKendoProvider.tsx` and lazy-loaded route chunks (starting with `ClientApp/src/features/kendoPilot/KendoGridPilotPage.tsx`). Premium/diamond features, trial keys, and commercial-only packages (`charts`, `excel-export`, `pdf`, `pivotgrid`, `scheduler`, `gantt`, `treelist`, etc.) must not be enabled without a separate commercial license purchase and owner ADR.

