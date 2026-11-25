# Repository Guidelines

## Project Structure & Module Organization

`AryamanBMS.slnx` is the solution entry point. The `AryamanBMS/` project contains the ASP.NET Core MVC application: controllers, Razor views, application data setup, view models, and static assets under `wwwroot/`. Supporting projects separate responsibilities: `AryamanBMS.Business/` for workflows and services, `AryamanBMS.Repositories/` for persistence, `AryamanBMS.Database/` for database concerns, `AryamanBMS.Models/` for shared domain models, and `AryamanBMS.Utilities/` for cross-cutting helpers. Keep dependencies flowing through these layers; consult `ARCHITECTURE_REFACTOR_PLAN.md` before moving types between projects.

## Build, Test, and Development Commands

Run commands from the repository root:

```powershell
dotnet restore AryamanBMS.slnx
dotnet build AryamanBMS.slnx
dotnet run --project AryamanBMS/AryamanBMS.csproj
dotnet publish AryamanBMS/AryamanBMS.csproj -c Release -o .\Publish
```

Restore downloads dependencies, build compiles all projects, run starts the local web app using `Properties/launchSettings.json`, and publish creates an IIS-ready release. Configure MySQL and development secrets before exercising database-backed features.

## Coding Style & Naming Conventions

Use standard C# conventions: four-space indentation, file-scoped or block namespaces consistent with the surrounding file, PascalCase for types and public members, camelCase for locals and parameters, and an `Async` suffix for asynchronous methods. Nullable reference types and implicit usings are enabled. Keep controllers thin, place reusable workflows in Business, persistence logic in Repositories, and shared entities in Models. Match existing Razor, JavaScript, and CSS organization; use kebab-case for new asset filenames such as `invoice-form.js`.

## Testing Guidelines

No automated test project is currently committed. For every change, run `dotnet build AryamanBMS.slnx --no-restore` and manually verify the affected role and workflow. Pay particular attention to authorization, attendance/leave calculations, document downloads, Excel/PDF generation, and SignalR notifications. New test projects should use names such as `AryamanBMS.Business.Tests`, with test files named `<Subject>Tests.cs` and behavior-focused test methods.

## Commit & Pull Request Guidelines

Recent history uses short, imperative summaries such as `Move location models to shared models`. Keep each commit focused and describe the outcome, not the editing process. Create branches like `feature/short-change-name`; `bms-system-main` is protected. Pull requests should explain the change, affected modules and roles, configuration or schema steps, and verification performed. Link relevant issues and include screenshots for visible UI changes. Never commit credentials, production data, generated publish output, or private documents.

<!-- code-review-graph MCP tools -->
## MCP Tools: code-review-graph

**This project has a knowledge graph. Start with the code-review-graph
MCP tools to narrow scope, then read the source.** The graph is cheaper than scanning files and
gives you structural context (callers, dependents, test coverage) that file search cannot.

### When to use graph tools FIRST

- **Exploring code**: `semantic_search_nodes_tool(include_source=True, expand_neighbors=True)`
- **Understanding impact**: `get_impact_radius_tool` instead of manually tracing imports
- **Code review**: `detect_changes_tool` + `get_review_context_tool` instead of reading entire files
- **Finding relationships**: `query_graph_tool` with callers_of/callees_of/imports_of/tests_for
- **Architecture questions**: `get_architecture_overview_tool` + `list_communities_tool`

### Verify in the source

- Answer from `include_source=True, expand_neighbors=True`; read a file only if truncated.
- Do not change code from graph output alone: for any non-trivial change,
  read the implementation and the relevant tests before concluding.
- Verify the exact source when touching behavior, database logic, migrations, retries, fallbacks,
  recovery, or compatibility code.
- When the graph and the source disagree, the source wins. The graph may be stale.
- An empty graph result can mean "not indexed" or "not statically visible", not "does not exist".

### Key Tools

| Tool | Use when |
| ------ | ---------- |
| `detect_changes_tool` | Reviewing code changes — gives risk-scored analysis |
| `get_review_context_tool` | Need source snippets for review — token-efficient |
| `get_impact_radius_tool` | Understanding blast radius of a change |
| `get_affected_flows_tool` | Finding which execution paths are impacted |
| `query_graph_tool` | Tracing callers, callees, imports, tests, dependencies |
| `semantic_search_nodes_tool` | Finding functions/classes by name or keyword |
| `get_architecture_overview_tool` | Understanding high-level codebase structure |
| `refactor_tool` | Planning renames, finding dead code |

### Workflow

1. The graph auto-updates on file changes (via hooks).
2. Use `detect_changes_tool` for code review.
3. Use `get_affected_flows_tool` to understand impact.
4. Use `query_graph_tool` pattern="tests_for" to check coverage.
<!-- /code-review-graph MCP tools -->
