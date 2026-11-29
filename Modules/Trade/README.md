# Trade module

See docs/TRADE_MODULE.md and ADR D-061.

The module is intentionally isolated from Accounting Domain and persistence. It reuses the Core `FiscalPeriod` and `WorkContext`; Trade does not own a parallel operational-period entity, table, or selector. Trade business records will store `TenantId` and `FiscalPeriodId` as logical references, validated by the Host. Its current foundation contains application ports and a Trade-owned EF Core context. The Host references Trade.Application and registers the CompanyAccessService/WorkContext-backed authorization adapter. Entitlement enforcement, permission catalog/assignment UI, API/UI use cases and Trade data migrations remain staged for follow-up work.

> **Dated note (2026-11-29; the paragraph above is kept as historical text):** "Trade business records will store `TenantId` and `FiscalPeriodId`" is superseded. ImportCase, Proforma and OrderRegistration are independent of `FiscalPeriod` (D-086 item 7; D-116). The legacy `TradeEntity.TenantId` actually holds `Company.Id`; D-120 (Accepted, NotImplemented) requires a physical rename to `CompanyId` plus a separate real `TenantId`, after the Core Tenant infrastructure (D-121). Current capability status (implementation and test coverage per layer; see the matrix for which tests were actually run): `docs/TRADE_STATUS_MATRIX.md`.
