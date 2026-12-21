# ProTransfer

A two-panel FTP, FTPS and SFTP client for Windows 11, for people who like the classic left-and-right layout.

Made by **ProtrackerAdamdru**.
Greets to Gawbul, DJ Misty, MonsterDonk and DJ Jax.

## One and done

ProTransfer is free for anyone to use, and it is given as it is: there is **no support and there are no feature requests**.
If you want more, fork it and change your own copy. The MIT licence (see `LICENSE`) allows that, as long as the
copyright notice stays in.

## What it does

- FTP, FTPS (explicit and implicit TLS) and SFTP. TLS 1.2 and 1.3 only.
- Checks server identity: certificates for FTPS, host keys for SFTP, and remembers your choice for each site.
- Site Manager and Quick Connect with history. Passwords are encrypted with Windows DPAPI and kept on your PC only.
- Several transfers at once, and big files split into parts, set per site.
- A queue that saves itself and can be restored after a crash, plus saving and loading queues by hand.
- Skip, resume or overwrite; failed files tried again; stuck transfers restarted.
- Skip list (case-sensitive, `*` and `?`), speed limit slider, select by pattern, edit a server file.
- Light and dark look, a log file kept for 7 days, and a password-locked backup of sites and settings.
- Keyboard shortcuts listed in Help (F1).

## Installing

Run **ProTransfer Setup.exe**. It installs for your Windows user only (no administrator needed), adds a Start menu
entry and a desktop shortcut, and appears in Settings > Apps to remove it. Your sites and settings stay on your PC
when ProTransfer is removed.

ProTransfer needs Microsoft's free **.NET 10 Desktop Runtime** (x64). Windows offers to fetch it the first time if it
is missing.

## Building

Needs the .NET 10 SDK.

```
dotnet build src/ProTransfer.csproj -c Release -r win-x64 --self-contained false -o out
dotnet run --project tools/pack/pack.csproj -- out solo
```

That gives `solo/ProTransfer.exe` as one file. `tools/build-setup.sh` then builds `ProTransfer Setup.exe` around it.

The libraries ProTransfer uses, and where each comes from, are listed in `lib/README.md`. All of them are MIT licensed.
