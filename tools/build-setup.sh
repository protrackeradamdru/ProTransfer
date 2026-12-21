# Builds ProTransfer Setup.exe from the packed ProTransfer.exe in /home/claude/solo.
set -e
cd /home/claude/ProTransfer
rm -rf /home/claude/sout /home/claude/ssolo; mkdir -p /home/claude/ssolo
dotnet build installer/Setup.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -p:DebugType=none -p:ProTransferExe=/home/claude/solo/ProTransfer.exe -o /home/claude/sout --nologo 2>&1 | grep -E " error|warn|Build succ" | grep -v "0 Warn" | sort -u
dotnet run --project tools/pack/pack.csproj -- /home/claude/sout /home/claude/ssolo Setup 2>&1 | tail -1
mv "/home/claude/ssolo/Setup.exe" "/home/claude/ssolo/ProTransfer Setup.exe"
ls -la /home/claude/ssolo
