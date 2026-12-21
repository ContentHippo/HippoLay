param([Parameter(Mandatory)][string[]]$Paths,
      [Parameter(Mandatory)][string]$PublisherSubject)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($PublisherSubject)) { throw 'Expected SignPath certificate subject is required.' }
foreach ($path in $Paths) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing signed file: $path" }
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or $null -eq $signature.TimeStamperCertificate) {
        throw "Missing trusted, timestamped Authenticode signature on $path ($($signature.Status))."
    }
    if ($signature.SignerCertificate.Subject -cne $PublisherSubject) {
        throw "Unexpected publisher on $path. Found $($signature.SignerCertificate.Subject)."
    }
    "PASS Authenticode signature: $path"
}
