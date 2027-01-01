# The machine link has its own cryptography

Date: 2026-12-26

The link of an application to an opencode server needs X25519, Ed25519 and AES-GCM. .NET has no Ed25519 in any version, X25519 only
from .NET 11 on and only where the operating system has it, and no AES-GCM on .NET Framework and `netstandard2.0`. We write what is missing ourselves,
about 1,000 lines with their reasons, instead of taking a cryptography library. The feature stays, because the SDK supports what opencode supports; no user
carries a library of 5 MB and its security notices for a feature that is off by default; and the link can live in the core package.

**What we accept.** Cryptography of one's own is usually a mistake, because an error does not show in use. So it is small, and the proof is
the larger half: Project Wycheproof's vectors and the RFCs' examples, opencode's recorded connection byte for byte, random cases from another
implementation, a reading by two independent readers, and the checks that no time depends on a secret
([the rule](../architecture/client-runtime.md#machine-link)). It is slower than a library: the start of one connection takes 4 ms instead of
0.5 on .NET 10 and 11, and 8 instead of 0.7 on .NET Framework (one Windows machine, 2026-12-26). That happens once for each connection. Files do not become slower: the modern targets keep .NET's AES-GCM, and on .NET Framework ours is
faster than the library's.

**What it is not.** It is internal, holds only what the link needs, and is not offered as a cryptography library.

## Considered options

- **`BouncyCastle.Cryptography`**, as first built: right and fast, but a library for everybody who takes the package.
- **A package of its own for the link:** only its users would carry the library, and everybody has one more package to find, version and publish.
- **.NET 11's X25519, where it exists:** a second implementation to test, and Ed25519 needs the same arithmetic anyway.
- **Native libraries of the operating system:** four ways to call them, and none has all three on every supported system.

## Reversal trigger

.NET gets Ed25519 on every target that the SDK supports (dotnet/runtime#63174), or an error is found that the proof above should have found.
