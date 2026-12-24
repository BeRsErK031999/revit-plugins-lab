#Requires -Version 5.1
# Reproduce the first Journal command without a running Revit or a visible window.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Bin,
    [Parameter(Mandatory = $true)][string]$RevitDir,
    [ValidateSet("2022","2024")][string]$RevitYear = "2024"
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$binPath = (Resolve-Path -LiteralPath $Bin).Path
$apiPath = (Resolve-Path -LiteralPath $RevitDir).Path
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$run = Join-Path $root ('artifacts\LiveQA\ColdUI\' + [Guid]::NewGuid().ToString('N'))
$empty = Join-Path $run 'empty'
[void][IO.Directory]::CreateDirectory($empty)
$source = Join-Path $run 'ColdWindowChecks.cs'
$exe = Join-Path $run 'ColdWindowChecks.exe'
[IO.File]::WriteAllText($source, @'
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

internal static class ColdWindowChecks
{
    static Assembly LoadedUi()
    {
        return AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "TrueBIM.Structures.UI");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA || !Environment.Is64BitProcess)
                throw new InvalidOperationException("Run the check in x64 STA.");
            string bin = args[0];
            if (Directory.GetFileSystemEntries(Environment.CurrentDirectory).Length != 0)
                throw new InvalidOperationException("The working directory must be empty.");
            // Do not load Revit's native UI or resolve assemblies on the add-in's behalf.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var adapter = Assembly.LoadFrom(Path.Combine(bin, "TrueBIM.Structures.Revit" + args[2] + ".dll"));
            var reference = adapter.GetReferencedAssemblies().Single(a => a.Name == "RevitAPIUI");
            var installed = AssemblyName.GetAssemblyName(Path.Combine(args[1], "RevitAPIUI.dll"));
            if (installed.Name != reference.Name || installed.Version.Major != reference.Version.Major)
                throw new InvalidOperationException("Revit API version mismatch.");
            var team = adapter.GetType("TrueBIM.Structures.Revit.Team.TeamWindow", true);
            var stats = Activator.CreateInstance(adapter.GetType("TrueBIM.Structures.Revit.Team.Activity", true), true);
            if (LoadedUi() != null) throw new InvalidOperationException("UI was loaded before TeamWindow.");
            Console.WriteLine("Cold start: adapter {0}, UI absent before constructor.", adapter.GetName().Version);
            // Construct the window only. ShowPage would focus it and read the user's journal.
            var window = (Window)Activator.CreateInstance(team,
                BindingFlags.NonPublic | BindingFlags.Instance, null,
                new object[] { "QA", null, "", false, stats }, null);
            try
            {
                var ui = LoadedUi();
                if (ui == null || ui.GetName().Version != adapter.GetName().Version ||
                    !String.Equals(ui.Location, Path.Combine(bin, "TrueBIM.Structures.UI.dll"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unexpected UI assembly or location.");
                if (!(window.FindName("LogTab") is RadioButton) || !(window.TryFindResource("Page") is Style) ||
                    !(window.TryFindResource("FieldHelpTip") is Style) || window.IsVisible)
                    throw new InvalidOperationException("Journal tab or bundled styles unavailable.");
                Console.WriteLine("PASS cold TeamWindow, Journal tab, shared controls and UI assembly location.");
            }
            finally { window.Close(); app.Shutdown(); }
            return 0;
        }
        catch (Exception error)
        {
            for (Exception e = error; e != null; e = e.InnerException)
                Console.Error.WriteLine("{0}: {1}", e.GetType().FullName, e.Message);
            return 1;
        }
    }
}
'@, [Text.UTF8Encoding]::new($true))

# Keep the executable outside the plug-in directory. Otherwise CLR probing can
# satisfy a broken cross-assembly ResourceDictionary URI and hide the regression.
$references = 'WindowsBase', 'PresentationCore', 'PresentationFramework' |
    ForEach-Object { "/reference:$framework\WPF\$_.dll" }
& "$framework\csc.exe" /nologo /target:exe /platform:x64 /warnaserror /codepage:65001 /reference:System.Xaml.dll @references "/out:$exe" $source
if ($LASTEXITCODE -ne 0) { throw 'Cold window test compilation failed.' }
Push-Location -LiteralPath $empty
try {
    & $exe $binPath $apiPath $RevitYear
    if ($LASTEXITCODE -ne 0) { throw 'Cold TeamWindow check failed.' }
}
finally { Pop-Location }
