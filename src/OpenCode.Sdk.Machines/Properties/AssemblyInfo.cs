using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("OpenCode.Sdk.Machines.Tests")]

// The whole package is one experimental family, so using experimental SDK members inside it is no consumer's opt-in.
[assembly: Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
