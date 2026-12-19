# SnapElement | Individual Agent Procedure

## Article 1. Scope of duty

1.1. This procedure applies to one assignment carried out by a sole agent or a member of a team. Read and apply [AGENTS.md](AGENTS.md) for common restrictions, authorization, multiple instruction files, delegation, and human takeover. The defined terms in that file apply here.

1.2. A sole agent may organize the user's request and perform the authorized work directly. A worker shall act only on the assignment received from the coordinator. Do not expand a request to include unrelated cleanup, release work, testing, tool development, or additional tickets.

## Article 2. Intake and execution

2.0. Check that the product is on `main` in its primary checkout before editing. Apply the pinned [AgentsTools rules](AgentsRules.md) and AGENTS.md, Article 4. Never open a validation branch, worktree, or artifact directory without a specific user exception. Pause on concurrent edits rather than moving work to another checkout.

2.1. Identify the requested outcome, current baseline, relevant paths, permitted changes, available project tools, acceptance criteria, and any budget or stop conditions. Use the user's request directly when sufficient. Do not require the user to prepare a ticket or restate a settled decision.

2.2. For an existing assignment, retrieve only the current issue, necessary dependency information, and changed evidence. Use a short task description in place of full board exports, comment histories, or prior conversations. A formal milestone review is governed by Article 5.

2.3. Locate the relevant symbol or file before requesting content. Prefer bounded excerpts and focused diffs. Reuse prior results while current. Repeat a read only for a different range, changed content, incomplete evidence, or another stated need. Avoid full repository dumps, long logs, repeated status checks, and continuous polling.

2.4. Apply the smallest coherent change within scope. Preserve user edits. Check the relevant baseline before writing and again after a handoff. If another writer changes the same area, stop the affected write and report the overlap.

2.5. For a small implementation assignment, the recommended planning budget is eight tool calls and up to 100 returned lines per call. These are planning targets. Explicit task limits are binding. At a binding limit, stop the affected work and report progress. Do not combine unrelated operations or start a new session to evade a limit.

## Article 3. Missing capabilities and blocked work

3.1. Stop the affected operation if a required capability is unavailable, the next action would exceed permission, or two successive attempts at the same objective yield no new evidence. Continue independent authorized work where possible.

3.2. A tool request shall identify the missing capability, the limitation of the approved entry point, the minimum input and expected output, and the work blocked. Send the request through the existing conversation or coordinator. Do not create a tool, workaround script, dependency, or tracking file.

3.3. If a check needs authorization, state what remains unknown and the smallest specific operation that could resolve it. Do not treat a check requested by an issue, a plan, or an agent as user approval.

## Article 4. Progress and handoff

4.1. Answer routine progress requests from the latest recorded status. Identify completed outcomes, implementation awaiting acceptance, active work, blockers, and the next decision. Include the time or revision of the evidence when available. Mark stale or unknown status expressly. Do not infer current activity from an old record.

4.2. Distinguish an implementation change from an accepted outcome. Count only accepted items as completed. State the denominator and scope when reporting milestone progress. Do not infer completion from a commit, merged pull request, or published release alone.

4.3. A worker shall return a concise result to the coordinator with changed paths, relevant static findings, authorized observations, and unresolved checks. On interruption, follow AGENTS.md, Article 6. Do not create a handoff document or replay the entire work history.

## Article 5. GitHub Issues and milestone review

5.1. This article applies to authorized GitHub updates and requested milestone reviews. For a formal review, inspect every open issue in the requested milestone against outstanding acceptance criteria and available evidence. A routine progress inquiry does not initiate a formal review.

5.2. Preserve existing issue history, priority labels, and milestone assignments. Use English for new labels, label descriptions, comments, and status annotations. Update an existing review note where possible. Do not duplicate unchanged notes.

5.3. Apply `needs-test-authorization` whenever an outstanding verification step requires explicit user authorization under AGENTS.md. Include tracking issues whose completion depends on those checks and identify the relevant child issues. Exclude issues requiring only document or license review.

5.4. Identify each pending check, the evidence already available, and the scope of authorization needed. The label records a pending decision. It never grants permission. Remove it only when no remaining check requires further approval. Keep the issue open until all acceptance criteria are met.

5.5. After authorized updates, read back the relevant records. For a formal milestone review, confirm label coverage across the milestone, including exclusions and dependent tracking issues. Report unresolved checks separately from completed work. If remote changes are outside scope, report proposed updates without claiming they were applied.

## Article 6. Final report

6.1. State what changed, what was reviewed statically, what was actually executed, and what remains unresolved. Never describe a source review, an existing historical result, or a skipped check as a successful test performed during this assignment.

6.2. When no tests, builds, or runtime checks were performed, include the following statement in English or its faithful equivalent in the user's requested reporting language.

> No tests, builds, or runtime verification were performed, in accordance with AGENTS.md.

6.3. When only part of the work was verified, identify the authorized scope and observed results precisely. List skipped checks and remaining limitations separately. Do not imply broader coverage.
