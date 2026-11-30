# RFC-001: S1 F03 — Price Override Policy

**Status:** Pending product decision
**Date:** 2026-11-30
**Scope:** Neverfade POS, Fashion/General Retail checkout

## Context

The S0 handoff lists S1 F03 as price override. The current BRD v2 says a cashier must not be able to type an arbitrary selling price, and the Phase 3E scope excludes free-form custom unit-price override.

These statements can coexist only if the override actor and control model are explicit.

## Decision options

1. **Keep current BRD:** no free-form override. Cashiers select configured price levels only; defer F03.
2. **Privileged override:** allow owner/admin only to set a per-line price; cashier remains unable to edit price. Require a reason and persist reference price, final price, actor, and timestamp. Supervisor approval/audit workflow remains in S2.
3. **Cashier override with approval:** allow a cashier to request a price change, but require an authorized supervisor to approve before quote/commit. This expands S1 and requires the BRD and approval workflow to be updated.

## Recommendation

Option 2 is the smallest interpretation that satisfies the S1 handoff while preserving the BRD's cashier restriction. Do not enable cashier overrides. Do not accept client-supplied prices without server-side role validation and quote revalidation.

## Release gate

No F03 override code or migration should be merged/deployed until Product confirms option 1, 2, or 3 and updates the normative requirement if needed.
