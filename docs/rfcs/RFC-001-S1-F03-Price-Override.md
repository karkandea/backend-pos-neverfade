# RFC-001: S1 F03 — Price Override Policy

**Status:** Implementation basis
**Date:** 2026-11-30
**Scope:** Neverfade POS, Fashion/General Retail checkout

## Context

The S0 handoff lists S1 F03 as price override at checkout. The BRD restricts cashiers from typing arbitrary selling prices. The decision log assigns price-affecting policy ownership to the owner; an admin may change it only when delegated.

The override is a POS checkout capability, not permission for the cashier role to edit prices.

## Agreed implementation boundary

- Owner can use a per-line price override.
- Owner can explicitly delegate the capability to admin.
- Cashier cannot set or submit an arbitrary price.
- Every override requires a reason and records actor, reference price, final price, quote/line identity, and timestamp.
- No price-delta limit is assumed until the owner defines one.
- No supervisor-approval flow is added to S1; approval workflow remains a later S2 concern.
- API validates the actor and quote snapshot. A client-supplied price alone is never trusted.

## Release gate

F03 must pass backend/API tests and migration rehearsal. It is not deployable until the S0 restore and real-API gates are green.
