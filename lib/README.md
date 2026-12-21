The libraries ProTransfer uses. Each is built unchanged from its published source for .NET 10, or copied unchanged:

- FluentFTP 55.1.0 (MIT): commit 162617d of https://github.com/robinrodricks/FluentFTP
- FluentFTP.BouncyCastle (MIT): same commit. Used only for servers that insist on TLS session reuse, which .NET cannot do.
- BouncyCastle.Cryptography 2.7.0 (MIT): tag release-2.7.0 of https://github.com/bcgit/bc-csharp, with BouncyCastle.build.txt as its project file.
- SSH.NET 2026.0.1 (MIT): tag 2026.0.1 (commit eaa52db) of https://github.com/sshnet/SSH.NET, with SshNet.build.txt as its project file. SshNet.ThisAssembly.txt stands in for the version class the publisher's build tool writes. Used for SFTP.
- Microsoft.Extensions.Logging.Abstractions (MIT): copied unchanged from Microsoft's own .NET 10.0.16 SDK (the plain, any-platform copy in its dotnet-user-jwts tool). SSH.NET needs it.
- Microsoft.Extensions.DependencyInjection.Abstractions (MIT): copied unchanged from the same place. The logging library above needs it.
