# No token access or secret reads occur when this file is loaded.
# MSBuild can inherit PowerShell 7's PSModulePath. Load the module belonging to
# this runtime explicitly, including its certificate provider and DPAPI cmdlets.
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1') -ErrorAction Stop
$SigningIdentity = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$SigningDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Popokey\CustomActivitiesSigning'
$SigningThumbprint = '1586FB787BD45270D870F90918EF887A121EB6DB'

function Enter-SigningLock {
    $mutex = [Threading.Mutex]::new($false, "Global\Popokey.CustomActivitiesSigning.$SigningIdentity")
    try {
        try { $acquired = $mutex.WaitOne([TimeSpan]::FromMinutes(10)) }
        catch [Threading.AbandonedMutexException] { $acquired = $true }
        if (!$acquired) { throw 'Timed out waiting for another signing operation.' }
        return $mutex
    } catch { $mutex.Dispose(); throw }
}

function Assert-SigningAcl([string]$Path, [switch]$Directory) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Signing storage must not be a link.' }
    $acl = Get-Acl -LiteralPath $Path
    if ($Directory -and !$acl.AreAccessRulesProtected) { throw 'Signing folder must have protected permissions.' }
    if ($acl.Owner -ne ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -and $acl.Owner -ne $SigningIdentity) { throw 'Unexpected signing storage owner.' }
    $rules = @($acl.Access)
    if (!$rules.Count) { throw 'Signing storage has no access rules.' }
    foreach ($rule in $rules) {
        if ($rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -ne $SigningIdentity -or $rule.AccessControlType -ne 'Allow') {
            throw 'Signing storage has unexpected access rules.'
        }
    }
}

function Initialize-SigningDirectory {
    if (!(Test-Path -LiteralPath $SigningDirectory)) {
        New-Item -ItemType Directory -Path $SigningDirectory | Out-Null
        & icacls.exe $SigningDirectory /inheritance:r /grant:r "*$($SigningIdentity):(OI)(CI)F" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not restrict signing storage permissions.' }
    }
    Assert-SigningAcl $SigningDirectory -Directory
}

# Transient card faults only: SCARD_F_COMM_ERROR, SCARD_E_UNEXPECTED, SCARD_E_COMM_DATA_LOST,
# SCARD_W_RESET_CARD. PIN results (0x8010006B wrong, 0x8010006C blocked, 0x8010006F not
# authenticated) are deliberately absent.
$RetryableCardErrors = @('80100013','8010001F','8010002F','80100068')

# Returns the code only when SignerSignEx2 itself reported a listed card fault, otherwise ''.
function Get-CardFaultCode($ErrorRecord) {
    # PowerShell wraps the .NET exception, so match the innermost message.
    if ($ErrorRecord.Exception.GetBaseException().Message -match '^SignerSignEx2 failed: 0x([0-9A-F]{8})$' -and $Matches[1] -in $RetryableCardErrors) { return $Matches[1] }
    return ''
}

# Returns the code when attempt.lock records a card fault. Any other content, including an
# empty or older lock, returns '' and still needs the PIN setup.
function Get-LockedCardFault {
    $lock = Join-Path $SigningDirectory 'attempt.lock'
    if (!(Test-Path -LiteralPath $lock)) { return '' }
    if ([IO.File]::ReadAllText($lock) -match '^Card fault 0x([0-9A-F]{8})\.' -and $Matches[1] -in $RetryableCardErrors) { return $Matches[1] }
    return ''
}

# A run signs many files (a Host build about 110), so two brief card faults in one run are
# likely. One retry per file, and at most this many in a run.
$MaxCardRetriesPerRun = 3

# Signs one file with at most one retry, only for a listed card fault and only while the run
# has retries left ($Retry.Used counts them).
# A failed SignerSignEx2 can still write to an MSI, so the retry starts from a verified copy
# of the original. The lock stays written until the caller has verified the signature.
function Invoke-CardSigning([string]$Path, [scriptblock]$Sign, [hashtable]$Retry, [int]$RetryDelaySeconds = 3) {
    $lock = Join-Path $SigningDirectory 'attempt.lock'
    $uncertain = 'An attempt began. Only explicit local setup may clear an unsuccessful attempt.'
    $original = Join-Path ([IO.Path]::GetTempPath()) ('signing-original-' + [guid]::NewGuid().ToString('N') + [IO.Path]::GetExtension($Path))
    try {
        [IO.File]::Copy($Path, $original)
        $originalHash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
        # Written BEFORE any token operation; a crash or failure leaves the
        # account locked across new processes, targets and later builds.
        [IO.File]::WriteAllText($lock, $uncertain)
        try { & $Sign }
        catch {
            $code = Get-CardFaultCode $_
            if (!$code) { throw }
            [IO.File]::WriteAllText($lock, "Card fault 0x$code. The PIN was not rejected.")
            if ($Retry.Used -ge $MaxCardRetriesPerRun) { throw }
            $Retry.Used++
            Write-Warning "Smart card fault 0x$code on $Path; restoring the original file and retrying once (retry $($Retry.Used) of $MaxCardRetriesPerRun in this run)."
            Start-Sleep -Seconds $RetryDelaySeconds
            [IO.File]::Copy($original, $Path, $true)
            if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $originalHash) { throw "Could not restore the original file before the retry: $Path" }
            [IO.File]::WriteAllText($lock, $uncertain)
            try { & $Sign }
            catch {
                $code = Get-CardFaultCode $_
                if ($code) { [IO.File]::WriteAllText($lock, "Card fault 0x$code. The PIN was not rejected.") }
                throw
            }
        }
    } finally {
        if (Test-Path -LiteralPath $original) { Remove-Item -LiteralPath $original -Force }
    }
}

# Clears the lock only when it records a card fault. Never reads or changes the saved PIN.
function Clear-CardFaultLock {
    $lock = Join-Path $SigningDirectory 'attempt.lock'
    if (!(Test-Path -LiteralPath $lock)) { return 'NotLocked' }
    Assert-SigningAcl $SigningDirectory -Directory
    if (!(Get-LockedCardFault)) { return 'Refused' }
    Remove-Item -LiteralPath $lock -Force
    return 'Cleared'
}

function Assert-SigningReady {
    if (!(Test-Path -LiteralPath $SigningDirectory)) { throw 'Run InstallerTools\Signing\Setup-Signing.ps1 under this Windows account first.' }
    Assert-SigningAcl $SigningDirectory -Directory
    if (Test-Path -LiteralPath (Join-Path $SigningDirectory 'attempt.lock')) {
        $cardFault = Get-LockedCardFault
        if ($cardFault) { throw "Signing is locked after smart card fault 0x$cardFault. The PIN was not rejected and is still saved. Check the YubiKey, then run Setup-Signing.ps1 -ClearCardFault. The PIN is not needed." }
        throw 'Signing is locked after a failed or interrupted attempt. Check the YubiKey and run Setup-Signing.ps1 explicitly to replace the saved PIN. No retry was attempted.'
    }
    $pinPath = Join-Path $SigningDirectory 'pin.dpapi'
    if (!(Test-Path -LiteralPath $pinPath)) { throw 'No saved signing PIN. Run InstallerTools\Signing\Setup-Signing.ps1.' }
    Assert-SigningAcl $pinPath
}
