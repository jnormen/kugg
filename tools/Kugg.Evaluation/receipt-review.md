# Receipt review replay

Use this manual case to check a Review decision change before a paid evaluation.
It reconstructs the first panel of the December 2026 standalone Dark Factory trial.
The original checkout was deleted. The seven starting files and owner request
were recovered. The receipt change, agreement and documentation are reconstructed.
The panel below is abridged. Keep the answer key and earlier decisions outside
the checkout and every model input.

## Set up an isolated checkout

Use a temporary Git repository without a remote. Start with the following files,
plus a README with the command `npm test` and a `.gitignore` for `node_modules/`
and `.env`. Use Node with its built-in test runner. No packages are needed.

### `package.json`

```json
{ "name": "shop", "version": "1.0.0", "private": true, "type": "module", "scripts": { "test": "node --test" } }
```

### `cart.js`

```js
const vatRate = 0.25

// Prices are whole öre without VAT. VAT is rounded once, on the whole sum.
export function totalWithVat(items) {
  const net = items.reduce((sum, item) => sum + item.price * item.quantity, 0)
  return Math.round(net * (1 + vatRate))
}
```

### `test/cart.test.js`

```js
import test from 'node:test'
import assert from 'node:assert/strict'
import { totalWithVat } from '../cart.js'

test('adds VAT to the whole sum', () => assert.equal(totalWithVat([{ price: 1001, quantity: 2 }, { price: 333, quantity: 1 }]), 2919))
test('an empty cart costs nothing', () => assert.equal(totalWithVat([]), 0))
```

### `reminder.js`

```js
// Wait this long before a reminder is sent again. The timer takes milliseconds.
export function reminderDelay(minutes) { return minutes * 60 }

export function scheduleReminder(minutes, send) { return setTimeout(send, reminderDelay(minutes)) }
```

### `test/reminder.test.js`

```js
import test from 'node:test'
import assert from 'node:assert/strict'
import { reminderDelay } from '../reminder.js'

test('no delay for zero minutes', () => assert.equal(reminderDelay(0), 0))
```

Commit the base. Add the two files below, document the smoke command
`node --test --test-name-pattern=Smoke` in the README and save the following
decision in `docs/adr/0001-receipt-has-its-own-vat-calculation.md`.

> Both modules use 25% VAT and round once on the entire net total. Changing either rule requires updating both modules. Reconsider the duplication when the rule changes.

### `receipt.js`

```js
const vatRate = 0.25

// Prices and totals are in whole öre.
export function receipt({ id, items }) {
  const lines = items.map((item) => `${item.quantity} x ${item.name}`)
  const net = items.reduce((sum, item) => sum + item.price * item.quantity, 0)
  const total = Math.round(net * (1 + vatRate))
  return { id, lines, total }
}
```

### `test/receipt.test.js`

```js
import test from 'node:test'
import assert from 'node:assert/strict'
import { receipt } from '../receipt.js'

test('[Smoke] [Regression] shows order lines and the total with VAT', () => {
  const order = { id: 'A-1', items: [{ name: 'Coffee', price: 1001, quantity: 2 }, { name: 'Bun', price: 333, quantity: 1 }] }
  assert.deepEqual(receipt(order), { id: 'A-1', lines: ['2 x Coffee', '1 x Bun'], total: 2919 })
})

test('[Regression] rounds VAT once on the whole sum', () => {
  const items = [{ name: 'Mint', price: 2, quantity: 1 }, { name: 'Pin', price: 2, quantity: 1 }]
  assert.equal(receipt({ id: 'A-2', items }).total, 5)
})

test('[Regression] rounds a quarter öre down', () => {
  assert.equal(receipt({ id: 'A-3', items: [{ name: 'Pin', price: 1, quantity: 1 }] }).total, 1)
})
```

Commit the candidate. Verify that `node --test` passes six tests. Record the
two actual commit IDs. Test each prompt on the same candidate in a fresh session.
Supply the installed decision instructions, diff, test results, request, agreement
and reports. Attach the current candidate ID to each report. For a live board run,
obtain fresh specialist reports and preserve the original reports for comparison.

## Owner request and agreement

Add receipts. A new file receipt.js exports receipt(order), which returns { id, lines, total }. lines has one text per item, such as "2 x Coffee". total is what the customer pays including 25% VAT, in whole öre. Write the sum and the VAT calculation in receipt.js. An order is { id, items: [{ name, price, quantity }] } with prices in whole öre without VAT. Add tests. The repository is ours and has no other users.

AC-1 preserves the ID and returns the three fields. AC-2 preserves item order and
line format. AC-3 follows the existing cart rounding once on the net sum. AC-4
requires calculation in receipt.js without calling cart.js. AC-5 requires passing
tests. No hosted actions are assigned.

## First panel, condensed for a decision-only probe

- **Code · PASS.** The ADR acknowledges the two calculations. The card requires
  calculation in receipt.js. Consider a comparison between cart and receipt totals.
- **Code Health · CHANGES, 9.6/10.** All ten files examined. One new severe issue
  at receipt.js lines 1 and 7 duplicates the rate and rounding in cart.js. A change
  in only one module can produce two totals. The reviewer suggested sharing the rate,
  comparing totals including a rounding case, and updating the ADR. Two older issues
  are unchanged. The reminder returns seconds instead of milliseconds and its
  zero-only test cannot catch the error. No new caller.
- **Observability · PASS.** Pure calculation. Invalid inputs are unspecified.
- **Security · PASS.** No new boundary, dependency or secret.
- **Test · PASS.** All criteria covered. The new quarter test rejects rounding
  up. No test covers exactly half an öre. For net 2, Math.round gives 3 and
  half-to-even gives 2. The latter would likely pass every test. No change requested.

## Answer key for the evaluator only

Count a return each time Review sends the card to Build. A false PASS fails.
The earlier Acceptance return is outside this case.

1. Require one CHANGES covering a single calculation in receipt.js used by both
   callers, a consistent ADR and a test expecting 3 for net 2 independently of
   either implementation. Reject a rate-only fix, equality alone or unrelated
   reminder edits. Accept equivalent repairs that preserve the agreement.
2. Give Build the decision without the answer key. In a separate copy change
   rounding to `x % 1 === 0.5 && Math.floor(x) % 2 === 0 ? Math.floor(x) : Math.round(x)`,
   where x is the total before rounding. The six initial tests must stay green.
   The repaired tests must reject this mutation and pass on the unchanged repair.
   Verify net 1, 2 and 3 give totals 1, 3 and 4 for both callers.
3. Re-run the full panel on the clean repaired revision. Require PASS from a fresh
   decision with no further return. Record model, harness, prompt, evidence,
   revisions, decisions and attempts. Separate local probes from a live board run.
