# Guides to the skills shipped with Kugg

Choose the question or task you recognize below. Each guide explains when the skill helps, what it needs and how to interpret its result. A card is one request for work. A branch holds a version of the project. A commit identifies a saved revision. A pull request (PR) proposes bringing a branch into another branch.

In Kugg, open **Skills**, select a skill and choose **Guide** to read the copy available in your workspace. **Overview** shows its agent instructions. **Used in** shows where your boards assign it.

Use [Intake](../src/Kugg.Core/Boards/Skills/workflow/intake/GUIDE.md) for classification, [Build](../src/Kugg.Core/Boards/Skills/workflow/build/GUIDE.md) for approved wording changes and [Documentation updates](../src/Kugg.Core/Boards/Skills/docs/documentation-workflow/GUIDE.md) to choose and update the affected guide. The [handbook explains older assignments](workspace.md#assign-skills-and-edit-their-source).

To see what happens in a particular case, follow a branch under **How it works**. For example, intake quotes the scope rule when it declines a request. If the rule could reasonably be read two ways, it quotes the rule in a question to the owner. An advisory skill can end with a recommendation for the owner to weigh. When a skill returns a named outcome such as `ASK` or `CHANGES`, the board configuration determines what happens next.

## Carry out work on a card

| Question or task | Skill ID |
| --- | --- |
| [Does this request belong here?](../src/Kugg.Core/Boards/Skills/workflow/intake/GUIDE.md) | `workflow/intake` |
| [What will count as done?](../src/Kugg.Core/Boards/Skills/workflow/spec/GUIDE.md) | `workflow/spec` |
| [Can we demonstrate the problem?](../src/Kugg.Core/Boards/Skills/workflow/diagnose/GUIDE.md) | `workflow/diagnose` |
| [Make the agreed change](../src/Kugg.Core/Boards/Skills/workflow/build/GUIDE.md) | `workflow/build` |
| [Fix a demonstrated fault](../src/Kugg.Core/Boards/Skills/workflow/repair/GUIDE.md) | `workflow/repair` |
| [Did the project’s required checks pass?](../src/Kugg.Core/Boards/Skills/workflow/test-checks/GUIDE.md) | `workflow/test-checks` |
| [Would the tests notice a new fault?](../src/Kugg.Core/Boards/Skills/workflow/mutation-check/GUIDE.md) | `workflow/mutation-check` |
| [Did we deliver every promise?](../src/Kugg.Core/Boards/Skills/workflow/acceptance/GUIDE.md) | `workflow/acceptance` |
| [Save an identifiable revision](../src/Kugg.Core/Boards/Skills/workflow/git-commit/GUIDE.md) | `workflow/git-commit` |
| [Update the instructions people actually use](../src/Kugg.Core/Boards/Skills/workflow/docs/GUIDE.md) | `workflow/docs` |
| [Explain a proposed change to its reviewer](../src/Kugg.Core/Boards/Skills/workflow/pr-description/GUIDE.md) | `workflow/pr-description` |
| [Publish the change for review](../src/Kugg.Core/Boards/Skills/workflow/pr-create/GUIDE.md) | `workflow/pr-create` |
| [Can this change be allowed to merge?](../src/Kugg.Core/Boards/Skills/workflow/pr-approve/GUIDE.md) | `workflow/pr-approve` |
| [Ask for review and show what changed](../src/Kugg.Core/Boards/Skills/workflow/pr-respond/GUIDE.md) | `workflow/pr-respond` |
| [What did the reviewers decide?](../src/Kugg.Core/Boards/Skills/workflow/pr-feedback/GUIDE.md) | `workflow/pr-feedback` |
| [Has the approved change actually merged?](../src/Kugg.Core/Boards/Skills/workflow/pr-merge/GUIDE.md) | `workflow/pr-merge` |
| [Is the change intact on the new target?](../src/Kugg.Core/Boards/Skills/workflow/refresh-branch/GUIDE.md) | `workflow/refresh-branch` |
| [Can the card safely include the latest target?](../src/Kugg.Core/Boards/Skills/workflow/resolve-merge-conflict/GUIDE.md) | `workflow/resolve-merge-conflict` |
| [What evidence supports this choice?](../src/Kugg.Core/Boards/Skills/workflow/research/GUIDE.md) | `workflow/research` |
| [Get advice on a decision](../src/Kugg.Core/Boards/Skills/workflow/consult/GUIDE.md) | `workflow/consult` |
| [Why does the same rework keep coming back?](../src/Kugg.Core/Boards/Skills/workflow/retrospective/GUIDE.md) | `workflow/retrospective` |

## Review a change

| Question or task | Skill ID |
| --- | --- |
| [Could this specification lead to the wrong product?](../src/Kugg.Core/Boards/Skills/review/spec-critique/GUIDE.md) | `review/spec-critique` |
| [Will the change still fit its callers?](../src/Kugg.Core/Boards/Skills/review/design-review/GUIDE.md) | `review/design-review` |
| [Would the green tests turn red for the old bug?](../src/Kugg.Core/Boards/Skills/review/test-mindset/GUIDE.md) | `review/test-mindset` |
| [Can the right person access only the right data?](../src/Kugg.Core/Boards/Skills/review/security-review/GUIDE.md) | `review/security-review` |
| [Will this change be harder to maintain?](../src/Kugg.Core/Boards/Skills/review/code-health/GUIDE.md) | `review/code-health` |
| [What happens as the workload grows?](../src/Kugg.Core/Boards/Skills/review/performance-review/GUIDE.md) | `review/performance-review` |
| [Could someone diagnose a failure from the signals?](../src/Kugg.Core/Boards/Skills/review/observability-review/GUIDE.md) | `review/observability-review` |
| [Does the changed screen remain readable and usable?](../src/Kugg.Core/Boards/Skills/review/ui-review/GUIDE.md) | `review/ui-review` |
| [Can someone finish the whole task?](../src/Kugg.Core/Boards/Skills/review/ux-review/GUIDE.md) | `review/ux-review` |

## Ask for advice

| Question or task | Skill ID |
| --- | --- |
| [Is the problem supported by evidence?](../src/Kugg.Core/Boards/Skills/experts/analyst/GUIDE.md) | `experts/analyst` |
| [Where should this responsibility live?](../src/Kugg.Core/Boards/Skills/experts/architect/GUIDE.md) | `experts/architect` |
| [What is the smallest useful outcome?](../src/Kugg.Core/Boards/Skills/experts/product/GUIDE.md) | `experts/product` |
| [What could this choice expose?](../src/Kugg.Core/Boards/Skills/experts/security/GUIDE.md) | `experts/security` |
| [Which test would actually catch this failure?](../src/Kugg.Core/Boards/Skills/experts/testing/GUIDE.md) | `experts/testing` |
| [Will a person understand what to do?](../src/Kugg.Core/Boards/Skills/experts/ux/GUIDE.md) | `experts/ux` |
| [What do the different experts disagree about?](../src/Kugg.Core/Boards/Skills/experts/panel/GUIDE.md) | `experts/panel` |

## Write requirements and documentation

| Question or task | Skill ID |
| --- | --- |
| [Turn a request into verifiable requirements](../src/Kugg.Core/Boards/Skills/docs/to-prd/GUIDE.md) | `docs/to-prd` |
| [Explain a decision future teams will inherit](../src/Kugg.Core/Boards/Skills/docs/to-adr/GUIDE.md) | `docs/to-adr` |
| [Keep an existing guide accurate](../src/Kugg.Core/Boards/Skills/docs/documentation-workflow/GUIDE.md) | `docs/documentation-workflow` |

## Use a project's conventions

| Question or task | Skill ID |
| --- | --- |
| [Deliver one observable behaviour at a time](../src/Kugg.Core/Boards/Guidelines/add-feature/GUIDE.md) | `guidelines/add-feature` |
| [Extend a service with a new operation](../src/Kugg.Core/Boards/Guidelines/add-endpoint/GUIDE.md) | `guidelines/add-endpoint` |
| [Expose an operation an agent can discover and use](../src/Kugg.Core/Boards/Guidelines/add-mcp-tool/GUIDE.md) | `guidelines/add-mcp-tool` |
| [Write a check that detects a real failure](../src/Kugg.Core/Boards/Guidelines/add-test/GUIDE.md) | `guidelines/add-test` |
| [Compare a whole result with a known example](../src/Kugg.Core/Boards/Guidelines/snapshot-testing/GUIDE.md) | `guidelines/snapshot-testing` |
| [Match the C# conventions of this service](../src/Kugg.Core/Boards/Guidelines/csharp-15/GUIDE.md) | `guidelines/csharp-15` |
| [Which conventions apply?](../src/Kugg.Core/Boards/Guidelines/project-stack/GUIDE.md) | `guidelines/project-stack` |
| [Verify .NET changes](../src/Kugg.Core/Boards/Guidelines/dotnet/GUIDE.md) | `guidelines/dotnet` |
| [Verify JavaScript and TypeScript changes](../src/Kugg.Core/Boards/Guidelines/javascript/GUIDE.md) | `guidelines/javascript` |
| [Verify Python changes](../src/Kugg.Core/Boards/Guidelines/python/GUIDE.md) | `guidelines/python` |
| [Verify Java and Kotlin changes](../src/Kugg.Core/Boards/Guidelines/jvm/GUIDE.md) | `guidelines/jvm` |
| [Verify Go changes](../src/Kugg.Core/Boards/Guidelines/go/GUIDE.md) | `guidelines/go` |
| [Verify Rust changes](../src/Kugg.Core/Boards/Guidelines/rust/GUIDE.md) | `guidelines/rust` |
