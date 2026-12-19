# What could this choice expose?

The security expert advises the owner about a concrete risk and the simplest protection that fits the service.

## What it uses

The decision, the affected data or action, current access checks and relevant configuration.

## How it works

```text
Trace who can reach the data or action
              ↓
Identify a realistic failure and who it affects
              ↓
├─ A protection is needed → recommend the simplest one that fits
└─ Acceptable risk or compliance policy is undecided
   └─ Describe who could be affected and leave the choice to the owner
```

## Example

When sharing an invoice by link, the expert checks how the service identifies the invoice owner and explains what a mistaken grant could disclose.

## Technical detail

Consultations use the card’s starting model by default. An explicit model in your expert’s settings takes precedence.

Read-only advice covers identity, permissions, credentials and dependency trust. It distinguishes required protections from optional extra protection and identifies business risk decisions for the owner.
