# Vision

Date: 2026-12-22

**Whatever OpenCode's own clients can do with the server, a .NET developer can do too, through a
typed API that feels natural in .NET.**

## Who it is for

.NET developers who talk to an opencode server from their own code: applications, services, tools,
and the sibling products of this organization.

## What done means

- Every operation of the server can be called, or the reason why the SDK does not offer it is
  written down. The generator's Contract inventory holds that state, and `ROADMAP.md` sums it up.
- What the SDK implements by hand behaves like OpenCode's own clients, or the maintainer has
  approved the difference ([ADR-0031](adr/0031-hand-written-behaviour-follows-upstream-as-a-north-star.md)).

Both start again with every new opencode release.

## What it is not

- Not an agent framework, an MCP server or a user interface. Sibling repositories own the first two.
- Not defined by its playground. OpenCode HQ is the showpiece: it teaches the SDK and proves it, but
  it never sets the SDK's scope.

## How it is used

- Every design, plan and brief for delegated work starts with the bold sentence above, word for word,
  and says which operations or which upstream behaviour it serves.
- Work that serves neither starts only when the maintainer decides so.
- Something that is missing is said out loud, before anything beside it grows.
- Only the maintainer changes this page.
