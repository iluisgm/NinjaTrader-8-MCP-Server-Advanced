# core — AgentBridge.Core

C# with **no NinjaTrader references** (`grep -rn "NinjaTrader" core/src` must stay empty).
Builds for `net48` (the framework NinjaTrader runs on) and `net8.0` (for tests here), C# 7.3.
It is installed into NinjaTrader **as source files** next to the AddOn (D-015); no DLL, no NuGet at runtime.
Test: `dotnet test core/tests`. Build check: `dotnet build core/AgentBridge.Core.csproj -c Release`.
