# zyAgentsTools

## SnapElement distribution

Use the permanent `SnapElement` branch for this project's distribution of [common rules](AgentsRules.md). Mount it at `AgentsTools/` and pin the release tag `SnapElement/v1.0.0` in the consuming repository. Keep project-specific policy and private configuration in the consuming repository. This baseline distributes shared rules only.

zyAgentsTools is a shared repository for AI agent tools and operating rules. It evolves continuously as projects contribute common requirements, reusable capabilities, and improvements to AgentsTools.

## Distribution

- The locked `main` branch contains the shared baseline. Only the owner may authorize a maintenance window for a reviewed baseline update.
- Each consuming project has one permanent branch named after the project. Changes specific to that project stay on its branch. A project branch is the integration line of this tools repository, never a temporary checkout of the product.
- Mount the project branch at `/AgentsTools/` as a Git submodule. Pin a reviewed commit and tag it as `<Project>/v<major>.<minor>.<patch>`. A branch setting alone does not update the parent repository's pin.
- Read [AgentsRules.md](AgentsRules.md) and the consuming project's instructions before work. Project-specific restrictions remain binding.

## Maintenance

Keep shared capabilities small and documented. Propose common improvements from individual project branches for explicit owner review. Never publish private source, work logs, credentials, generated evidence, user data, SDKs, or local caches. Review changes to the submodule pin before adopting an update. Installing this repository grants no execution privileges.
