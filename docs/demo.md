# Interactive baseline walkthrough

This demo captures real Avalonia controls, compares them in an isolated file store, and uses the real browser review UI for approvals. It covers a first baseline, an intentional update, an unwanted regression, repair without approval, and failed-test restrictions. The screenshots below were captured from the running review server; IDs, timestamps, OS, and architecture will differ on your machine.

Requires .NET 10 and Node 22. Run commands from the repository root. No npm install or browser automation package is needed.

## 1. Capture the first baseline candidates

```sh
node samples/Review.Demo/demo.mjs start
node samples/Review.Demo/demo.mjs review
```

`start` builds the CLI/sample and creates a **new** session under `.visual/demo/`. Each session has its own `jcv.json`, `checkout-demo` project, and store. It does not change your normal project configuration or baselines. `review` opens the loopback review server; keep that terminal running. Use `review --no-open` to print the URL without launching a browser.

The first run captures `checkout/order-summary` and `checkout/payment`. Both are **new**, and the visual gate returns **1**. The missing baseline is expected: candidates cannot establish their own expected result.

![First run: two new snapshots and no approved baseline](images/demo/01-new-snapshots.jpg)

Click each snapshot's **name** to inspect it. Its **checkbox** separately controls approval selection. The order summary and payment page are independent checkpoints, rather than two competing versions of one image.

## 2. Select, confirm, or cancel an approval

Select both checkboxes. Enter an actor such as **Demo reviewer** and a reason such as **Establish the reviewed checkout baseline**. Click **Approve selected (2)**.

![Both initial snapshots selected with an actor and approval reason](images/demo/02-select-and-approve.jpg)

The confirmation names the project/channel, number of snapshots, expected baseline revision, and your reason. Choose **Cancel** once to try backing out. This leaves the candidates selected and makes **no baseline change**; it does not record a rejection.

![Cancelled confirmation: both snapshots remain selected and the expected revision is still empty](images/demo/03-cancelled-approval.jpg)

Submit again and confirm. Expand **Baseline approval history** to see the actor, reason, source run, and new revision.

![Initial approval saved with an immutable revision and approval history](images/demo/04-baseline-approved.jpg)

The historical run still says **new** and the run badge still says **changed**. Approval creates a new baseline; it does not rewrite old results. The next stage first recaptures the original design and asserts **two matched** before making any visual update.

## 3. Inspect an intentional visual update

In a second terminal:

```sh
node samples/Review.Demo/demo.mjs update
```

Reload the review page and select the newest run, labelled `demo/02-intended-refresh` in the catalogue. Expect **1 changed · 1 matched**. The order summary is unchanged. The payment page gains a teal secure-payment CTA and reassurance copy; its price remains **£24.00**.

![Payment update compared with the previously approved baseline](images/demo/05-update-comparison.jpg)

Use **View → Difference** to highlight pixels exceeding the configured tolerance. The metrics and bounds refer to the original image dimensions.

![Difference view highlighting the intentional button and copy changes](images/demo/06-update-difference.jpg)

Use **View → Overlay** to compare alignment, then adjust **Candidate opacity**. **Zoom → 100%** and **200%** inspect native pixels; **Fit** returns to the available space.

![Overlay view with adjustable candidate opacity](images/demo/07-update-overlay.jpg)

## 4. Update only the selected baseline

Switch back to **Side by side**. Select only `checkout/payment`; leave the matched order summary unchecked. Enter **Use the secure checkout CTA and reassurance copy**, then approve and confirm.

![Only the changed payment snapshot selected for the baseline update](images/demo/08-selective-update.jpg)

The new revision retains the unselected order summary and replaces the selected payment image. Approval history now contains both decisions.

![Updated baseline history retaining both approval reasons](images/demo/10-updated-baseline-history.jpg)

If another review advances the channel while your page is open, a stale approval fails rather than overwriting that baseline:

![Stale approval rejected because another approval already advanced the baseline](images/demo/09-stale-approval-conflict.jpg)

To reproduce that case, open the same pending run in two browser tabs. Approve in one; submit the old selection in the other without reloading. Reload to see the current history. To review those candidates against the new baseline, use `jcv recompare RUN_ID --config SESSION/jcv.json`, or the MCP `recompare_run` tool. The walkthrough's next command instead recaptures the updated design and asserts that it matches.

## 5. Reject an unwanted regression

```sh
node samples/Review.Demo/demo.mjs regression
```

The script first verifies the approved update, then captures a deliberately wrong **£240.00** payment button. Reload the browser and select `demo/03-do-not-approve`. Expect **1 changed · 1 matched**, with visual gate **1**.

![Wrong price: keep this candidate unselected and unapproved](images/demo/11-reject-regression.jpg)

**Reject this change by leaving it unapproved.** Keep its checkbox unchecked and do not confirm an approval. The approved £24.00 image stays in the channel. You can also cancel an accidentally opened confirmation before it submits.

There is currently **no Reject button, rejection reason, or persistent rejected status**. The candidate remains a changed historical result, and a fresh capture of the same regression continues to fail. Do not approve a defect simply to turn the gate green; fix the application and capture again.

## 6. Fix and recapture without changing the baseline

```sh
node samples/Review.Demo/demo.mjs fix
```

This restores the intended secure-payment design and asserts **two matched**, visual gate **0**, with **no additional approval**. Reload and select `demo/04-fixed-without-approval`.

![The fixed capture matches both existing baselines with zero changed pixels](images/demo/12-fixed-matched.jpg)

The bad run stays visible in the catalogue. Expand baseline history: it still has only the two intended approvals. A matching run is the evidence that the fix agrees with the existing baseline.

## 7. Failed tests and portable reports

Optionally capture an intentional test failure after both screenshots were produced:

```sh
node samples/Review.Demo/demo.mjs error
```

Reload and select `demo/05-intentional-test-failure`. The visual gate is **2**. The images remain inspectable, but snapshot checkboxes and approval are disabled. Matching screenshots cannot make a failed test run approvable.

![Intentional failed test with retained screenshots and disabled approval](images/demo/13-error-approval-disabled.jpg)

Export the latest run and print the session's history:

```sh
node samples/Review.Demo/demo.mjs report
node samples/Review.Demo/demo.mjs status
```

Open the printed `report/index.html` to share a self-contained, read-only review with its images. It cannot approve anything. Stop the live server with **Ctrl+C**. Run `start` again for a fresh isolated session; previous sessions remain available on disk. `latest.json` selects the session used by subsequent commands, so finish one walkthrough before starting another.

| Stage | Expected snapshots | Visual gate | Baseline effect |
| --- | --- | --- | --- |
| Initial capture | 2 new | 1 | None until confirmed approval |
| First browser approval | Historical run stays new | — | First revision, 2 selected snapshots |
| Initial verification | 2 matched | 0 | None |
| Intentional update | 1 changed, 1 matched | 1 | None until approval |
| Selective browser approval | Historical run stays changed | — | Second revision, 1 selected replacement |
| Update verification | 2 matched | 0 | None |
| Unwanted regression | 1 changed, 1 matched | 1 | None; leave unapproved |
| Repair | 2 matched | 0 | None |
| Intentional failed test | Captures retained; error run | 2 | Approval forbidden |

The runner checks expected gate codes and snapshot counts, and refuses to continue if the required earlier approval is missing. All displayed payment controls are local sample UI; the demo performs no payment or external service call.

### Using the MCP server alongside the demo

The same store is readable through MCP: start `jcv mcp --config SESSION/jcv.json --targets TARGETS.json`, with `{"schemaVersion":1,"targets":[]}` in the targets file. Use `list_runs`, `get_run`, `get_baseline`, and `get_snapshot_image` to inspect the browser workflow's results, or `recompare_run` after approval. Browser and CLI approvals advance the same channel. See [MCP setup](mcp.md) for client configuration; the MCP server deliberately leaves approval to the CLI/browser.
