# Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
# Checks the language files against the built-in tables and the ids the code uses:
#   pwsh -File tools/check-l10n.ps1
# Reports: broken JSON, duplicate keys, ids used by code but missing, and placeholders a
# translation uses but the English text does not. It does not measure translation coverage.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$langDir = Join-Path $repo 'src\InterchangeArchitect\lang'
$wordsFile = Join-Path $repo 'src\InterchangeArchitect\Localization\Words.cs'
$srcDir = Join-Path $repo 'src'
$problems = 0
function Problem([string]$text) { Write-Host $text; $script:problems++ }

# A raw duplicate-key scan (ConvertFrom-Json keeps the last one, and the game refuses a file with duplicates).
function DuplicateKeys([string]$path) {
    $text = Get-Content -LiteralPath $path -Raw -Encoding UTF8
    $keys = [regex]::Matches($text, '"((?:[^"\\]|\\.)*)"\s*:') | ForEach-Object { $_.Groups[1].Value }
    $seen = @{}
    foreach ($k in $keys) {
        if ($seen.ContainsKey($k)) { Problem "duplicate id in $(Split-Path $path -Leaf): $k" }
        $seen[$k] = $true
    }
}

function Load-Json([string]$path) {
    if (-not (Test-Path $path)) { Problem "missing language file: $path"; return @{} }
    DuplicateKeys $path
    try {
        $obj = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        $map = @{}
        foreach ($p in $obj.PSObject.Properties) {
            if ($p.Value -isnot [string]) { Problem "not a string in $(Split-Path $path -Leaf): $($p.Name)" }
            $map[$p.Name] = [string]$p.Value
        }
        return $map
    } catch { Problem "cannot parse $(Split-Path $path -Leaf): $($_.Exception.Message)"; return @{} }
}

$en = Load-Json (Join-Path $langDir 'en-US.json')
$zh = Load-Json (Join-Path $langDir 'zh-HANS.json')
if ($en.Count -eq 0) { Write-Output "no English words; stopping."; exit 1 }
"words: en $($en.Count), zh $($zh.Count)"

# English values are English: no CJK characters may leak into the English table.
foreach ($k in $en.Keys) { if ($en[$k] -match '[\u3000-\u303f\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\uff00-\uffef]') { Problem "English word contains CJK characters: $k" } }

# Built-in tables must agree with the shipped JSON.
$lines = Get-Content -LiteralPath $wordsFile
function BuiltinEntries([string]$marker) {
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match $marker) { $start = $i; break } }
    $entries = @{}
    for ($i = $start + 1; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\s*\};\s*$') { break }
        $m = [regex]::Match($lines[$i], '^\s*\{\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)"\s*\},?\s*$')
        if (-not $m.Success) { continue }
        $k = $m.Groups[1].Value
        if ($entries.ContainsKey($k)) { Problem "duplicate id in Words.cs: $k" }
        $entries[$k] = $m.Groups[2].Value
    }
    return $entries
}
$enBuiltin = BuiltinEntries 'EnglishWords = new Dictionary'
$zhBuiltin = BuiltinEntries 'ChineseWords = new Dictionary'
foreach ($k in $enBuiltin.Keys) { if (-not $en.ContainsKey($k)) { Problem "built-in English id missing from en-US.json: $k" } }
foreach ($k in $zhBuiltin.Keys) { if (-not $zh.ContainsKey($k)) { Problem "built-in Chinese id missing from zh-HANS.json: $k" } }
foreach ($k in $enBuiltin.Keys) { if ($en.ContainsKey($k) -and $en[$k] -ne $enBuiltin[$k]) { Problem "en-US.json differs from Words.cs: $k" } }
foreach ($k in $zhBuiltin.Keys) { if ($zh.ContainsKey($k) -and $zh[$k] -ne $zhBuiltin[$k]) { Problem "zh-HANS.json differs from Words.cs: $k" } }

# Ids used by code and UI must exist (dynamic prefixes excepted).
$used = @{}
foreach ($file in (Get-ChildItem -LiteralPath $srcDir -Recurse -Include *.cs, *.ts, *.tsx -File | Where-Object { $_.FullName -notmatch 'node_modules|\\build\\|\\obj\\|Words\.cs|fallbacks\.ts' })) {
    $text = [System.IO.File]::ReadAllText($file.FullName)
    foreach ($m in [regex]::Matches($text, '"(IA\.[A-Za-z0-9._]+)"')) { $used[$m.Groups[1].Value] = $true }
}
foreach ($k in @($used.Keys | Where-Object { -not $_.EndsWith('.') })) {
    if (-not $en.ContainsKey($k) -and -not $zh.ContainsKey($k)) { Problem "code uses an id with no word: $k" }
}
"ids used by code: $($used.Count)"

# Placeholders: a translation may use fewer placeholders, never an index English does not use.
foreach ($k in $en.Keys) {
    if (-not $zh.ContainsKey($k)) { continue }
    $enMax = ([regex]::Matches($en[$k], '\{(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Measure-Object -Maximum).Maximum
    $extra = @([regex]::Matches($zh[$k], '\{(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Where-Object { $null -ne $enMax -and $_ -gt $enMax })
    if ($extra.Count -gt 0) { Problem "translation uses an argument the English text does not: $k" }
}


# Every other language file: parse it, refuse duplicate keys, and keep placeholders within English's.
foreach ($file in (Get-ChildItem -LiteralPath $langDir -Filter *.json -File)) {
    if ($file.Name -in @('en-US.json', 'zh-HANS.json')) { continue }
    DuplicateKeys $file.FullName
    $words = Load-Json $file.FullName
    if ($words.Count -eq 0) { continue }
    foreach ($k in $words.Keys) {
        if (-not $en.ContainsKey($k) -and -not ($k.StartsWith("IA.Tip.") -or $k.StartsWith("IA.Help."))) { Problem "language file $(Split-Path $file.FullName -Leaf) has an id English does not: $k"; continue }
        $enMax = ([regex]::Matches($en[$k], '\{(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Measure-Object -Maximum).Maximum
        $extra = @([regex]::Matches($words[$k], '\{(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Where-Object { $null -ne $enMax -and $_ -gt $enMax })
        if ($extra.Count -gt 0) { Problem "language file $(Split-Path $file.FullName -Leaf) uses an argument English does not: $k" }
    }
}
"language files: " + (Get-ChildItem -LiteralPath $langDir -Filter *.json -File | Measure-Object).Count


# The panel fallback table is generated from the same words as en-US.json: compare them.
$fallbackPath = Join-Path $repo 'src\InterchangeArchitect.UI\src\lib\fallbacks.ts'
if (Test-Path $fallbackPath) {
    $text = Get-Content -LiteralPath $fallbackPath -Raw -Encoding UTF8
    $map = @{}
    foreach ($m in [regex]::Matches($text, '"((?:[^"\\\\]|\\\\.)*)"\s*:\s*"((?:[^"\\\\]|\\\\.)*)"')) { $map[$m.Groups[1].Value] = [regex]::Unescape($m.Groups[2].Value) }
    if ($map.Count -ne $en.Count) { Problem "fallbacks.ts has $($map.Count) ids, en-US.json has $($en.Count)" }
    foreach ($k in $en.Keys) {
        if (-not $map.ContainsKey($k)) { Problem "fallbacks.ts is missing: $k" }
        elseif ($map[$k] -ne $en[$k]) { Problem "fallbacks.ts differs from en-US.json: $k" }
    }
}

if ($problems -eq 0) { "ok"; exit 0 }
"problems: $problems"
exit 1
