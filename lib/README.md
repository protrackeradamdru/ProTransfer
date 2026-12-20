Three libraries, each built unchanged from its published source for .NET 10:

- FluentFTP 55.1.0 (MIT): commit 162617d of https://github.com/robinrodricks/FluentFTP
- FluentFTP.BouncyCastle (MIT): same commit. Used only for servers that insist on TLS session reuse, which .NET cannot do.
- BouncyCastle.Cryptography 2.7.0 (MIT): tag release-2.7.0 of https://github.com/bcgit/bc-csharp, with BouncyCastle.build.txt as its project file.
