# Third-Party Notices

This repository's own code is licensed under the MIT License in [`LICENSE`](LICENSE). It also
carries content derived from third-party projects, reproduced here with each project's notice as
its license requires.

## opencode

Upstream project: [anomalyco/opencode](https://github.com/anomalyco/opencode)

Derived content in this repository:

- `spec/openapi.json` — the accepted snapshot of upstream's `packages/protocol/openapi.json`, at
  the exact commit [`spec/SNAPSHOT.md`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/spec/SNAPSHOT.md) pins. It is produced from upstream's own
  generator, so it is a derived copy rather than an independent description.
- `spec/patches/` — snapshot-production patches whose context lines quote upstream TypeScript
  source. The patches themselves are this repository's work; the quoted context is upstream's.
- `tests/OpenCode.Sdk.Machines.Tests/Link/` — upstream's recorded link handshake and join string, copied from
  its tests.
- `external/opencode` — a submodule reference. Nothing of it is redistributed by this repository;
  a clone fetches it from upstream directly.

Generated SDK source under `src/OpenCode.Sdk/` is emitted by this repository's own generator from
the accepted snapshot. Upstream's notice follows.

```
MIT License

Copyright (c) 2025 opencode

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Polyfill

Upstream project: [SimonCropp/Polyfill](https://github.com/SimonCropp/Polyfill)

Derived content: Polyfill is a source-only package, so its source is compiled into this
repository's packages. Its notice follows.

```
MIT License

Copyright (c) Simon Cropp

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## BearSSL

Upstream project: [BearSSL](https://www.bearssl.org/)

Derived content: `src/OpenCode.Sdk.Machines/Internal/Cryptography/Ghash.cs` follows the method of BearSSL's
`src/hash/ghash_ctmul.c`. Its notice follows.

```
Copyright (c) 2016 Thomas Pornin <pornin@bolet.org>

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS
BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN
ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Project Wycheproof

Upstream project: [C2SP/wycheproof](https://github.com/C2SP/wycheproof)

Derived content: `x25519_test.json`, `ed25519_test.json` and `aes_gcm_test.json` in
`tests/OpenCode.Sdk.Machines.Tests/Cryptography/Fixtures/`, unchanged copies from `testvectors_v1` at commit
`cb2308fa39a7451e03405ef4796d62dc9924d82d`, under the
Apache License 2.0, whose text is beside them in `wycheproof-LICENSE`. They are test data and are in no package.
