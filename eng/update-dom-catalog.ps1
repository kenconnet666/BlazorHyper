[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$version = '8.0.13'
$packageUrl = "https://registry.npmjs.org/@mdn/browser-compat-data/-/browser-compat-data-$version.tgz"
$expectedSha512 = 'jR1x+1UHDwYUBr2JLOuLucZGyAF7XphpxFbWQoUSwKgHt2zlMidfRSJ/0C3yC7vRBxMOjJF2edptu8kz0BGWrw=='
$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$catalogRoot = Join-Path $repositoryRoot "packages/zui/Zui.Dom/catalog/bcd-$version"
$domGeneratedFile = Join-Path $repositoryRoot 'packages/zui/Zui.Dom/Generated/DomCatalog.g.cs'
$uiGeneratedFile = Join-Path $repositoryRoot 'packages/zui/Zui.Blazor/Generated/UiElements.g.cs'

[System.IO.Directory]::CreateDirectory($catalogRoot) | Out-Null
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($domGeneratedFile)) | Out-Null
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($uiGeneratedFile)) | Out-Null

$http = [System.Net.Http.HttpClient]::new()
try {
    $archiveBytes = $http.GetByteArrayAsync($packageUrl).GetAwaiter().GetResult()
}
finally {
    $http.Dispose()
}

$actualSha512 = [Convert]::ToBase64String(
    [System.Security.Cryptography.SHA512]::HashData($archiveBytes))
if ($actualSha512 -ne $expectedSha512) {
    throw "browser-compat-data archive integrity mismatch. Expected $expectedSha512, got $actualSha512."
}

$memory = [System.IO.MemoryStream]::new($archiveBytes, $false)
$gzip = [System.IO.Compression.GZipStream]::new(
    $memory,
    [System.IO.Compression.CompressionMode]::Decompress,
    $false)
$tar = [System.Formats.Tar.TarReader]::new($gzip, $false)
$dataJson = $null
$licenseText = $null

try {
    while ($entry = $tar.GetNextEntry()) {
        if ($entry.Name -notin @('package/data.json', 'package/LICENSE')) {
            continue
        }

        $reader = [System.IO.StreamReader]::new(
            $entry.DataStream,
            [System.Text.UTF8Encoding]::new($false),
            $true,
            65536,
            $true)
        try {
            $text = $reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }

        if ($entry.Name -eq 'package/data.json') {
            $dataJson = $text
        }
        else {
            $licenseText = $text
        }
    }
}
finally {
    $tar.Dispose()
    $gzip.Dispose()
    $memory.Dispose()
}

if ($null -eq $dataJson -or $null -eq $licenseText) {
    throw 'Expected browser-compat-data entries were not found.'
}

$document = [System.Text.Json.JsonDocument]::Parse($dataJson)
try {
    $root = $document.RootElement
    $html = $root.GetProperty('html')
    $svg = $root.GetProperty('svg')
    Write-Verbose ("html keys: " + (($html.EnumerateObject() | ForEach-Object { $_.Name }) -join ', '))
    Write-Verbose ("svg keys: " + (($svg.EnumerateObject() | ForEach-Object { $_.Name }) -join ', '))

    $htmlElements = @(
        $html.GetProperty('elements').EnumerateObject() |
            ForEach-Object { $_.Name } |
            Where-Object { $_ -notmatch '^_' } |
            Sort-Object -CaseSensitive
    )
    $htmlAttributes = @(
        $html.GetProperty('global_attributes').EnumerateObject() |
            ForEach-Object { $_.Name } |
            Where-Object { $_ -notmatch '^_' -and $_ -ne 'data_attributes' } |
            Sort-Object -CaseSensitive
    )
    $svgElements = @(
        $svg.GetProperty('elements').EnumerateObject() |
            ForEach-Object { $_.Name } |
            Where-Object { $_ -notmatch '^_' } |
            Sort-Object -CaseSensitive
    )
    $svgAttributes = @(
        $svg.GetProperty('global_attributes').EnumerateObject() |
            ForEach-Object {
                if ($_.Name -eq 'xml_lang') { 'xml:lang' }
                elseif ($_.Name -eq 'xml_space') { 'xml:space' }
                else { $_.Name }
            } |
            Where-Object { $_ -notmatch '^_' -and $_ -ne 'data_attributes' } |
            Sort-Object -CaseSensitive
    )
}
finally {
    $document.Dispose()
}

function Convert-ToIdentifier([string] $name) {
    $parts = $name -split '[^A-Za-z0-9]+' | Where-Object { $_.Length -gt 0 }
    $builder = [System.Text.StringBuilder]::new()
    foreach ($part in $parts) {
        [void]$builder.Append([char]::ToUpperInvariant($part[0]))
        if ($part.Length -gt 1) {
            [void]$builder.Append($part.Substring(1))
        }
    }

    $identifier = $builder.ToString()
    if ($identifier.Length -eq 0 -or [char]::IsDigit($identifier[0])) {
        $identifier = "Item$identifier"
    }

    return $identifier
}

function Convert-ToMethodName([string] $name) {
    $builder = [System.Text.StringBuilder]::new()
    foreach ($character in $name.ToCharArray()) {
        if ([char]::IsLetterOrDigit($character)) {
            [void]$builder.Append([char]::ToUpperInvariant($character))
        }
    }

    $method = $builder.ToString()
    if ($method.Length -eq 0 -or [char]::IsDigit($method[0])) {
        $method = "ELEMENT$method"
    }

    return $method
}

$dom = [System.Text.StringBuilder]::new()
[void]$dom.AppendLine('// <auto-generated />')
[void]$dom.AppendLine('// Generated from @mdn/browser-compat-data 8.0.13 (CC0-1.0).')
[void]$dom.AppendLine('#nullable enable')
[void]$dom.AppendLine()
[void]$dom.AppendLine('namespace Zui.Dom;')
[void]$dom.AppendLine()
[void]$dom.AppendLine('public static class HtmlTags')
[void]$dom.AppendLine('{')
foreach ($name in $htmlElements) {
    $identifier = Convert-ToIdentifier $name
    [void]$dom.Append("    public static DomTag $identifier { get; } = DomTag.Html(`"$name`");")
    [void]$dom.AppendLine()
}
[void]$dom.AppendLine('}')
[void]$dom.AppendLine()
[void]$dom.AppendLine('public static class SvgTags')
[void]$dom.AppendLine('{')
foreach ($name in $svgElements) {
    $identifier = Convert-ToIdentifier $name
    [void]$dom.Append("    public static DomTag $identifier { get; } = DomTag.Svg(`"$name`");")
    [void]$dom.AppendLine()
}
[void]$dom.AppendLine('}')
[void]$dom.AppendLine()
[void]$dom.AppendLine('public static class DomAttributes')
[void]$dom.AppendLine('{')
$ariaAttributes = @(
    'aria-activedescendant', 'aria-atomic', 'aria-autocomplete', 'aria-braillelabel',
    'aria-brailleroledescription', 'aria-busy', 'aria-checked', 'aria-colcount',
    'aria-colindex', 'aria-colspan', 'aria-controls', 'aria-current', 'aria-describedby',
    'aria-description', 'aria-details', 'aria-disabled', 'aria-errormessage', 'aria-expanded',
    'aria-flowto', 'aria-haspopup', 'aria-hidden', 'aria-invalid', 'aria-keyshortcuts',
    'aria-label', 'aria-labelledby', 'aria-level', 'aria-live', 'aria-modal',
    'aria-multiline', 'aria-multiselectable', 'aria-orientation', 'aria-owns',
    'aria-placeholder', 'aria-posinset', 'aria-pressed', 'aria-readonly', 'aria-relevant',
    'aria-required', 'aria-roledescription', 'aria-rowcount', 'aria-rowindex',
    'aria-rowspan', 'aria-selected', 'aria-setsize', 'aria-sort', 'aria-valuemax',
    'aria-valuemin', 'aria-valuenow', 'aria-valuetext'
)
$allAttributes = @($htmlAttributes + $svgAttributes + $ariaAttributes + 'role' | Sort-Object -Unique -CaseSensitive)
foreach ($name in $allAttributes) {
    $identifier = Convert-ToIdentifier $name
    [void]$dom.Append("    public static DomAttributeName $identifier { get; } = DomAttributeName.Known(`"$name`");")
    [void]$dom.AppendLine()
}
[void]$dom.AppendLine('}')

$methodNames = @{}
$reservedUiMethods = @{
    'ELEMENT' = $true
    'REACTIVE' = $true
    'TEXT' = $true
}
$ui = [System.Text.StringBuilder]::new()
[void]$ui.AppendLine('// <auto-generated />')
[void]$ui.AppendLine('// Generated from @mdn/browser-compat-data 8.0.13 (CC0-1.0).')
[void]$ui.AppendLine('#nullable enable')
[void]$ui.AppendLine()
[void]$ui.AppendLine('using System.Runtime.CompilerServices;')
[void]$ui.AppendLine('using Zui.Dom;')
[void]$ui.AppendLine()
[void]$ui.AppendLine('namespace Zui.Blazor;')
[void]$ui.AppendLine()
[void]$ui.AppendLine('public partial class Ui')
[void]$ui.AppendLine('{')
foreach ($name in $htmlElements) {
    $method = Convert-ToMethodName $name
    if ($reservedUiMethods.ContainsKey($method)) {
        $method = "HTML_$method"
    }
    if ($methodNames.ContainsKey($method)) {
        throw "DOM method collision: '$name' and '$($methodNames[$method])' -> '$method'."
    }
    $methodNames[$method] = $name
    $identifier = Convert-ToIdentifier $name
    [void]$ui.AppendLine("    public void $method(")
    [void]$ui.AppendLine('        Action<ElementBuilder>? compose = null,')
    [void]$ui.AppendLine('        UiKey? key = null,')
    [void]$ui.AppendLine('        [CallerFilePath] string file = "",')
    [void]$ui.AppendLine('        [CallerLineNumber] int line = 0,')
    [void]$ui.AppendLine('        [CallerMemberName] string member = "") =>')
    [void]$ui.AppendLine("        Element(HtmlTags.$identifier, compose, key, new UiCallsite(file, line, member));")
    [void]$ui.AppendLine()
    [void]$ui.AppendLine("    public void $method(")
    [void]$ui.AppendLine('        string? text,')
    [void]$ui.AppendLine('        Action<ElementBuilder>? configure = null,')
    [void]$ui.AppendLine('        UiKey? key = null,')
    [void]$ui.AppendLine('        [CallerFilePath] string file = "",')
    [void]$ui.AppendLine('        [CallerLineNumber] int line = 0,')
    [void]$ui.AppendLine('        [CallerMemberName] string member = "") =>')
    [void]$ui.AppendLine("        Element(HtmlTags.$identifier, element =>")
    [void]$ui.AppendLine('        {')
    [void]$ui.AppendLine('            configure?.Invoke(element);')
    [void]$ui.AppendLine('            element.TEXT(text, line);')
    [void]$ui.AppendLine('        }, key, new UiCallsite(file, line, member));')
    [void]$ui.AppendLine()
}
foreach ($name in $svgElements) {
    $method = Convert-ToMethodName $name
    if ($reservedUiMethods.ContainsKey($method) -or $methodNames.ContainsKey($method)) {
        $method = "SVG_$method"
    }
    if ($methodNames.ContainsKey($method)) {
        throw "DOM method collision for SVG element '$name' -> '$method'."
    }
    $methodNames[$method] = $name
    $identifier = Convert-ToIdentifier $name
    [void]$ui.AppendLine("    public void $method(")
    [void]$ui.AppendLine('        Action<ElementBuilder>? compose = null,')
    [void]$ui.AppendLine('        UiKey? key = null,')
    [void]$ui.AppendLine('        [CallerFilePath] string file = "",')
    [void]$ui.AppendLine('        [CallerLineNumber] int line = 0,')
    [void]$ui.AppendLine('        [CallerMemberName] string member = "") =>')
    [void]$ui.AppendLine("        Element(SvgTags.$identifier, compose, key, new UiCallsite(file, line, member));")
    [void]$ui.AppendLine()
    [void]$ui.AppendLine("    public void $method(")
    [void]$ui.AppendLine('        string? text,')
    [void]$ui.AppendLine('        Action<ElementBuilder>? configure = null,')
    [void]$ui.AppendLine('        UiKey? key = null,')
    [void]$ui.AppendLine('        [CallerFilePath] string file = "",')
    [void]$ui.AppendLine('        [CallerLineNumber] int line = 0,')
    [void]$ui.AppendLine('        [CallerMemberName] string member = "") =>')
    [void]$ui.AppendLine("        Element(SvgTags.$identifier, element =>")
    [void]$ui.AppendLine('        {')
    [void]$ui.AppendLine('            configure?.Invoke(element);')
    [void]$ui.AppendLine('            element.TEXT(text, line);')
    [void]$ui.AppendLine('        }, key, new UiCallsite(file, line, member));')
    [void]$ui.AppendLine()
}
[void]$ui.AppendLine('}')

[System.IO.File]::WriteAllText($domGeneratedFile, $dom.ToString(), [System.Text.UTF8Encoding]::new($false))
[System.IO.File]::WriteAllText($uiGeneratedFile, $ui.ToString(), [System.Text.UTF8Encoding]::new($false))
[System.IO.File]::WriteAllText(
    (Join-Path $catalogRoot 'LICENSE.browser-compat-data.txt'),
    $licenseText,
    [System.Text.UTF8Encoding]::new($false))

$snapshot = [ordered]@{
    source = '@mdn/browser-compat-data'
    version = $version
    package = $packageUrl
    sha512 = $expectedSha512
    license = 'CC0-1.0'
    htmlElements = $htmlElements
    htmlGlobalAttributes = $htmlAttributes
    ariaAttributes = $ariaAttributes
    svgElements = $svgElements
    svgAttributes = $svgAttributes
}
$snapshot | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $catalogRoot 'snapshot.json') -Encoding utf8NoBOM

Write-Host "Updated DOM metadata snapshot bcd-$version with $($htmlElements.Count) HTML elements, $($svgElements.Count) SVG elements, and $($allAttributes.Count) attributes."
