# Strict check of a vendor-trust.json before it is packaged or installed: the SAME rules Server.exe applies at
# start (Server/Infrastructure/Licensing/VendorTrustFile.Parse), so a file that would stop the installed service
# is refused before anything is published, copied or replaced. Mirrors scripts/lib/check-vendor-trust-file.mjs.
#   - at most 64 KiB, no "PRIVATE" anywhere (public keys only)
#   - a JSON object with exactly: formatVersion (the integer 1), licenseKeys, provisioningKeys, revocationKeys
#   - every purpose a non-empty object; key ids 1-128 characters of [A-Za-z0-9_-], unique per purpose
#     (duplicated names, also in escaped form, are refused by the strict walk below, as the server does)
#   - every value the base64 SubjectPublicKeyInfo of an ECDSA P-256 public key (uncompressed point); where
#     the runtime can import such a key (PowerShell 7) the point is imported as well
# Windows PowerShell 5.1 and PowerShell 7; StrictMode-clean. Throws with the server's reason text; returns nothing when valid.

# Strict JSON walk (ConvertFrom-Json keeps the last of two equal names, reads 1.0 as a number and, in
# PowerShell 7, accepts comments and trailing commas; Server.exe does none of that). Returns the raw top-level
# formatVersion token; $null when the text is not strict JSON or an object names a member twice (names are
# compared after decoding and without case, as the server's key ids are).
function Get-FaranouStrictFormatVersion([string] $Json) {
    $token = [regex]'\G[ \t\r\n]*(?:(?<s>"(?:[^"\\\x00-\x1f]|\\["\\/bfnrt]|\\u[0-9a-fA-F]{4})*")|(?<p>[{}\[\]:,])|(?<v>-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|true|false|null))'
    $stack = New-Object System.Collections.Stack
    $state = 'value'
    $name = $null
    $version = ''
    $position = 0
    $length = $Json.TrimEnd([char[]]" `t`r`n").Length
    while ($position -lt $length) {
        $match = $token.Match($Json, $position)
        if (-not $match.Success) { return $null }
        $position += $match.Length
        $punct = $match.Groups['p'].Value
        $isString = $match.Groups['s'].Success
        $scalar = $isString -or $match.Groups['v'].Success
        if (($state -eq 'name' -or $state -eq 'nameOrClose') -and $isString) {
            $name = [regex]::Unescape($match.Groups['s'].Value.Substring(1, $match.Groups['s'].Length - 2))
            if (-not $stack.Peek().Names.Add($name)) { return $null }
            $state = 'colon'
        } elseif ($state -eq 'colon' -and $punct -ceq ':') {
            $state = 'value'
        } elseif (($state -eq 'value' -or $state -eq 'valueOrClose') -and ($punct -ceq '{' -or $punct -ceq '[')) {
            $stack.Push(@{ Object = ($punct -ceq '{'); Names = (New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)) })
            $state = if ($punct -ceq '{') { 'nameOrClose' } else { 'valueOrClose' }
        } elseif (($state -eq 'value' -or $state -eq 'valueOrClose') -and $scalar) {
            if ($stack.Count -eq 1 -and $name -ceq 'formatVersion') { $version = $match.Value.Trim() }
            $state = 'commaOrClose'
        } elseif ($state -eq 'commaOrClose' -and $punct -ceq ',' -and $stack.Count -gt 0) {
            $state = if ($stack.Peek().Object) { 'name' } else { 'value' }
        } elseif (($state -eq 'commaOrClose' -or $state -eq 'nameOrClose' -or $state -eq 'valueOrClose') -and $stack.Count -gt 0 -and
            (($punct -ceq '}' -and $stack.Peek().Object) -or ($punct -ceq ']' -and -not $stack.Peek().Object))) {
            $null = $stack.Pop()
            $state = 'commaOrClose'
        } else {
            return $null
        }
    }
    if ($state -ne 'commaOrClose' -or $stack.Count -ne 0) { return $null }
    return $version
}

function Assert-FaranouVendorTrustFile([string] $Path) {
    $refused = "The vendor trust file '$Path' was refused: "
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw ($refused + 'it does not exist.') }
    $file = Get-Item -LiteralPath $Path
    if ($file.Length -gt 65536) { throw ($refused + 'it is too large.') }
    $text = [IO.File]::ReadAllText($file.FullName)
    if ($text -match '(?i)PRIVATE') { throw ($refused + 'it must contain public keys only.') }
    $json = $text.TrimStart([char]0xFEFF)
    if ($json.TrimStart() -notlike '{*') { throw ($refused + 'unknown format.') }
    $versionToken = Get-FaranouStrictFormatVersion $json
    if ($null -eq $versionToken) { throw ($refused + 'it is not strict JSON or uses a name twice.') }
    try { $trust = ConvertFrom-Json -InputObject $json -ErrorAction Stop }
    catch { throw ($refused + 'it is not valid JSON.') }

    $purposes = 'licenseKeys', 'provisioningKeys', 'revocationKeys'
    foreach ($property in $trust.PSObject.Properties) {
        if ($property.Name -cne 'formatVersion' -and $purposes -cnotcontains $property.Name) { throw ($refused + 'unknown format.') }
    }
    $version = $trust.PSObject.Properties['formatVersion']
    # Read as an integer by the server: the raw token has to be exactly 1 (not 1.0, not "1").
    if (-not $version -or -not ($version.Value -is [int] -or $version.Value -is [long]) -or $version.Value -ne 1 -or
        $versionToken -cne '1') {
        throw ($refused + 'unknown format.')
    }

    foreach ($purpose in $purposes) {
        $keys = $trust.PSObject.Properties[$purpose]
        if (-not $keys -or $null -eq $keys.Value -or $keys.Value -isnot [System.Management.Automation.PSCustomObject] -or
            @($keys.Value.PSObject.Properties).Count -eq 0) {
            throw ($refused + 'a key purpose is missing.')
        }
        foreach ($key in $keys.Value.PSObject.Properties) {
            if ($key.Name -cnotmatch '^[A-Za-z0-9_-]{1,128}$' -or $key.Value -isnot [string] -or
                -not (Test-FaranouP256PublicKey ([string]$key.Value))) {
                throw ($refused + 'a key entry is not an ECDSA P-256 public key.')
            }
        }
    }
}

# The base64 SubjectPublicKeyInfo of an ECDSA P-256 public key: SEQUENCE { SEQUENCE { id-ecPublicKey,
# prime256v1 }, BIT STRING { 0x04 || X || Y } } = 91 bytes.
function Test-FaranouP256PublicKey([string] $Base64) {
    $compact = $Base64 -replace '[ \t\r\n]', ''
    if ($compact -cnotmatch '^[A-Za-z0-9+/]+={0,2}$' -or ($compact.Length % 4) -ne 0) { return $false }
    try { $bytes = [Convert]::FromBase64String($compact) } catch { return $false }
    if ($bytes.Length -ne 91) { return $false }
    $head = [BitConverter]::ToString($bytes, 0, 27).Replace('-', '').ToLowerInvariant()
    if ($head -cne '3059301306072a8648ce3d020106082a8648ce3d03010703420004') { return $false }
    # Where the runtime knows the curve (.NET Framework 4.7+, PowerShell 7) the point is imported as well, so an
    # off-curve point is refused exactly as the server's import refuses it; byte arrays only (no Span binding).
    $curve = $null
    try { $curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256 } catch { $curve = $null }
    if ($null -eq $curve) { return $false }
    $point = New-Object System.Security.Cryptography.ECPoint
    $point.X = [byte[]]$bytes[27..58]
    $point.Y = [byte[]]$bytes[59..90]
    $parameters = New-Object System.Security.Cryptography.ECParameters
    $parameters.Curve = $curve
    $parameters.Q = $point
    # Any failure to import (off-curve point, unsupported curve, provider error) refuses the key.
    $ecdsa = $null
    try {
        $ecdsa = [System.Security.Cryptography.ECDsa]::Create()
        $ecdsa.ImportParameters($parameters)
        return ($ecdsa.KeySize -eq 256)
    }
    catch { return $false }
    finally { if ($ecdsa) { $ecdsa.Dispose() } }
}
