# Strict check of a vendor-trust.json before it is packaged or installed: the SAME rules Server.exe applies at
# start (Server/Infrastructure/Licensing/VendorTrustFile.Parse), so a file that would stop the installed service
# is refused before anything is published, copied or replaced. Mirrors scripts/lib/check-vendor-trust-file.mjs.
#   - at most 64 KiB, no "PRIVATE" anywhere (public keys only)
#   - a JSON object with exactly: formatVersion (the integer 1), licenseKeys, provisioningKeys, revocationKeys
#   - every purpose a non-empty object; key ids 1-128 characters of [A-Za-z0-9_-], unique per purpose
#     (ConvertFrom-Json already refuses duplicated, case-insensitively equal names, as the server does)
#   - every value the base64 SubjectPublicKeyInfo of an ECDSA P-256 public key (uncompressed point); where
#     the runtime can import such a key (PowerShell 7) the point is imported as well
# Windows PowerShell 5.1 and PowerShell 7; StrictMode-clean. Throws with the server's reason text; returns nothing when valid.

function Assert-FaranouVendorTrustFile([string] $Path) {
    $refused = "The vendor trust file '$Path' was refused: "
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw ($refused + 'it does not exist.') }
    $file = Get-Item -LiteralPath $Path
    if ($file.Length -gt 65536) { throw ($refused + 'it is too large.') }
    $text = [IO.File]::ReadAllText($file.FullName)
    if ($text -match '(?i)PRIVATE') { throw ($refused + 'it must contain public keys only.') }
    $json = $text.TrimStart([char]0xFEFF)
    if ($json.TrimStart() -notlike '{*') { throw ($refused + 'unknown format.') }
    try { $trust = ConvertFrom-Json -InputObject $json -ErrorAction Stop }
    catch { throw ($refused + 'it is not valid JSON.') }

    $purposes = 'licenseKeys', 'provisioningKeys', 'revocationKeys'
    foreach ($property in $trust.PSObject.Properties) {
        if ($property.Name -cne 'formatVersion' -and $purposes -cnotcontains $property.Name) { throw ($refused + 'unknown format.') }
    }
    $version = $trust.PSObject.Properties['formatVersion']
    # Read as an integer by the server: the raw token has to be exactly 1 (not 1.0, not "1").
    if (-not $version -or -not ($version.Value -is [int] -or $version.Value -is [long]) -or $version.Value -ne 1 -or
        $json -notmatch '"formatVersion"\s*:\s*1\s*[,}]') {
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
    if ($null -eq $curve) { return $true }
    $point = New-Object System.Security.Cryptography.ECPoint
    $point.X = [byte[]]$bytes[27..58]
    $point.Y = [byte[]]$bytes[59..90]
    $parameters = New-Object System.Security.Cryptography.ECParameters
    $parameters.Curve = $curve
    $parameters.Q = $point
    $ecdsa = [System.Security.Cryptography.ECDsa]::Create()
    try {
        $ecdsa.ImportParameters($parameters)
        return ($ecdsa.KeySize -eq 256)
    }
    catch [System.Security.Cryptography.CryptographicException] { return $false }
    catch { return $true }
    finally { $ecdsa.Dispose() }
}
