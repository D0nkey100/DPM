# Rebuilds app\DPM.exe from src\. Close DPM first.
dotnet publish "$PSScriptRoot\src\Dpm.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "$PSScriptRoot\app" -nologo
