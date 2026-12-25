# Runs commands against a test core for a while and records what it costs. soak.ps1 -Minutes 30 -Out results.csv
# Uses the pipe named in JARVIS_PIPE, so it never touches the owner's own copy.
param([int]$Minutes = 30, [string]$Out = "soak.csv", [string]$App = "$PSScriptRoot\..\dist\app")
if (-not $env:JARVIS_PIPE) { throw "Set JARVIS_PIPE to a test pipe first." }
$ask = "what should I do today", "what's blocking me", "which sponsors need a reply", "what time is it", "aaj kya karna hai", "how much work is left", "remind me to check the soak test", "I finished check the soak test", "show my sponsorships", "what happens if I delay the script"
$procs = { Get-Process JarvisCore, Jarvis -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "*JARVIS*" } }
$last = @{}; $n = 0; $bad = 0; $times = @(); $end = (Get-Date).AddMinutes($Minutes); "time,process,workingMB,privateMB,handles,threads,cpuPercent" | Set-Content $Out
while ((Get-Date) -lt $end) {
    foreach ($q in $ask) { $w = [Diagnostics.Stopwatch]::StartNew(); $r = & "$App\jarvis-cli.exe" ask $q 2>&1 | Out-String; $n++; if ($LASTEXITCODE -ne 0) { $bad++; "$q -> $r" | Add-Content "$Out.errors" } elseif ($r -match '\[[\w.]+, ([\d.]+) ms') { $times += [double]$Matches[1] }; Start-Sleep -Milliseconds 400 }
    Start-Sleep 12
    foreach ($p in & $procs) { $now = Get-Date; $cpu = 0; if ($last[$p.Id]) { $cpu = 100 * ($p.TotalProcessorTime - $last[$p.Id].Cpu).TotalSeconds / ($now - $last[$p.Id].At).TotalSeconds / [Environment]::ProcessorCount }; $last[$p.Id] = @{ Cpu = $p.TotalProcessorTime; At = $now }; "{0:HH:mm:ss},{1},{2:0.0},{3:0.0},{4},{5},{6:0.00}" -f $now, $p.Name, ($p.WorkingSet64 / 1MB), ($p.PrivateMemorySize64 / 1MB), $p.HandleCount, $p.Threads.Count, $cpu | Add-Content $Out }
}
$s = $times | Sort-Object; "commands $n, failed $bad, median $($s[[int]($s.Count * .5)]) ms, p95 $($s[[int]($s.Count * .95)]) ms, max $($s[-1]) ms"
