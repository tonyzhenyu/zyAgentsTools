# zyAgentsTools

## SnapElement distribution

Use the permanent `SnapElement` branch for this project's distribution of [common rules](AgentsRules.md), [project policy](AGENTS.md), [individual procedure](AGENT.md), and the [SnapDev source preview](SnapDev/README.md). Mount it at `AgentsTools/` and pin a reviewed commit. Keep task grants and private configuration outside both repositories. The [interface manifest](SnapDev.json) remains disabled until the host opts in.

zyAgentsTools is a shared repository for AI agent tools and operating rules. It evolves continuously as projects contribute common requirements, reusable capabilities, and improvements to AgentsTools.

## Distribution

- The locked `main` branch contains the shared baseline. Only the owner may authorize a maintenance window for a reviewed baseline update.
- Each consuming project has one permanent branch named after the project. Changes specific to that project stay on its branch. A project branch is the integration line of this tools repository, never a temporary checkout of the product.
- Mount the project branch at `/AgentsTools/` as a Git submodule. Pin a reviewed commit and tag it as `<Project>/v<major>.<minor>.<patch>`. A branch setting alone does not update the parent repository's pin.
- Read [AgentsRules.md](AgentsRules.md) and the consuming project's instructions before work. Project-specific restrictions remain binding.

## Maintenance

Keep shared capabilities small and documented. Propose common improvements from individual project branches for explicit owner review. Never publish private source, work logs, credentials, generated evidence, user data, SDKs, or local caches. Review changes to the submodule pin before adopting an update. Installing this repository grants no execution privileges.
