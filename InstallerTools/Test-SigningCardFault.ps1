# Checks the smart card fault retry, file restore and lock rules in Signing.Common.ps1.
# Uses a fake signer and a temporary folder: never touches the YubiKey, saved PIN or real lock.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Signing\Signing.Common.ps1')
# A real static .NET method, so PowerShell wraps its exception as it does for the real signer.
Add-Type -TypeDefinition 'public static class FakeCardSigner { public static void Fail(string message) { throw new System.Exception(message); } }'
$SigningDirectory = Join-Path ([IO.Path]::GetTempPath()) ('SigningCardFault-Test-' + [guid]::NewGuid().ToString('N'))
$lock = Join-Path $SigningDirectory 'attempt.lock'
$target = Join-Path $SigningDirectory 'package.msi'
$script:checks = 0
function Check([bool]$Condition, [string]$Name) { if (!$Condition) { throw "FAILED: $Name" }; $script:checks++ }
# Runs one signing with a scripted result per attempt; '' succeeds. A failing attempt also
# writes to the file, as SignerSignEx2 does to an MSI. Records what each attempt started from.
function Run([string[]]$Results, [hashtable]$Retry = @{ Used = 0 }) {
    [IO.File]::WriteAllText($target, 'original')
    $script:results = $Results; $script:attempts = 0; $script:seen = @(); $script:lockDuring = @(); $script:message = ''
    try {
        Invoke-CardSigning -Path $target -Retry $Retry -RetryDelaySeconds 0 -WarningAction SilentlyContinue -Sign {
            $result = $script:results[$script:attempts]; $script:attempts++
            $script:seen += [IO.File]::ReadAllText($target)
            $script:lockDuring += [IO.File]::ReadAllText($lock)
            if ($result) { [IO.File]::AppendAllText($target, ' partial'); [FakeCardSigner]::Fail($result) }
            [IO.File]::AppendAllText($target, ' signed')
        }
    } catch { $script:message = $_.Exception.GetBaseException().Message }
}
$card = 'SignerSignEx2 failed: 0x8010001F'
$WarningPreference = 'SilentlyContinue'
Initialize-SigningDirectory
try {
    Run @('')
    Check ($attempts -eq 1 -and !$message -and [IO.File]::ReadAllText($target) -eq 'original signed') 'success signs once'
    Check ((Test-Path -LiteralPath $lock) -and !(Get-LockedCardFault)) 'the lock stays, uncertain, until the caller verifies'

    foreach ($code in $RetryableCardErrors) {
        Run @("SignerSignEx2 failed: 0x$code",'')
        Check ($attempts -eq 2 -and !$message) "0x$code retries once and succeeds"
        Check ($seen[1] -eq 'original' -and [IO.File]::ReadAllText($target) -eq 'original signed') "0x$code retry starts from the original file"
        Check (($lockDuring -match '^Card fault').Count -eq 0) "0x$code lock is uncertain while the card is in use"
    }

    Run @($card,$card)
    Check ($attempts -eq 2 -and $message -eq $card) 'a second card fault on the same file stops signing'
    $locked = ''; try { Assert-SigningReady } catch { $locked = $_.Exception.Message }
    Check ($locked.StartsWith('Signing is locked') -and $locked.Contains('-ClearCardFault')) 'a card fault lock still blocks and names the reset'
    Check ((Clear-CardFaultLock) -eq 'Cleared' -and !(Test-Path -LiteralPath $lock)) 'a card fault lock clears without the PIN'
    Check ((Clear-CardFaultLock) -eq 'NotLocked') 'nothing to clear is reported'

    # One run shares its count across files: three of them may recover, a fourth fault stops.
    $shared = @{ Used = 0 }
    foreach ($number in 1..3) {
        Run @($card,'') $shared
        Check ($attempts -eq 2 -and !$message -and $shared.Used -eq $number) "retry $number of the run succeeds"
    }
    Run @('') $shared
    Check ($attempts -eq 1 -and !$message -and $shared.Used -eq 3) 'a file without a fault uses no retry'
    Run @($card,'') $shared
    Check ($attempts -eq 1 -and $message -eq $card -and (Get-LockedCardFault) -eq '8010001F') 'at most three retries per run'

    foreach ($failure in @('SignerSignEx2 failed: 0x8010006B','SignerSignEx2 failed: 0x8010006C','SignerSignEx2 failed: 0x8010006F','Set PIN failed: 0x8010001F','Acquire silent CNG key failed: 0x8010001F')) {
        Run @($failure,'')
        Check ($attempts -eq 1 -and $message -eq $failure) "never retried: $failure"
        Check ((Clear-CardFaultLock) -eq 'Refused' -and (Test-Path -LiteralPath $lock)) "needs PIN setup: $failure"
    }
    Run @($card,'SignerSignEx2 failed: 0x8010006B')
    Check ($attempts -eq 2 -and (Clear-CardFaultLock) -eq 'Refused') 'a PIN error on the retry needs PIN setup'

    foreach ($content in @('','An attempt began. Only explicit local setup may clear an unsuccessful attempt.','Card fault 0x8010006B. The PIN was not rejected.')) {
        [IO.File]::WriteAllText($lock, $content)
        Check ((Clear-CardFaultLock) -eq 'Refused') "refuses lock content '$content'"
    }
    Write-Output "Passed $checks checks. No token, saved PIN or real lock was used."
} finally {
    # Only the two synthetic files created above; never recurse.
    foreach ($path in @($lock,$target)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
    if (Test-Path -LiteralPath $SigningDirectory) { Remove-Item -LiteralPath $SigningDirectory }
}
