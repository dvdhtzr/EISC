<#
.SYNOPSIS
Checks backup encryption without a database (M27 part 5): a file round-trips with its key, cannot be read without it
or with another key, and a changed byte is refused. The key may not sit in the backup folder. Every byte is invented.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '..\..\deploy\windows-native\EiscDatabase.psm1') -Force
$work = Join-Path ([IO.Path]::GetTempPath()) ('eisc-backup-crypto-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

function Assert-That([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-Refused([scriptblock]$Action, [string]$Expected, [string]$Message) {
    try { & $Action } catch {
        Assert-That ($_.Exception.Message -like "*$Expected*") "$Message Got: $($_.Exception.Message)"
        return
    }
    throw "$Message Nothing was refused."
}

$keyPath = Join-Path $work 'keys\backup.key'
$id = New-EiscBackupKeyFile $keyPath
$key = Read-EiscBackupKey $keyPath

try {
    Assert-Refused { New-EiscBackupKeyFile $keyPath } 'already exists' 'A key file was overwritten.'
    Assert-That ($key.Id -eq $id -and $id -match '^[0-9a-f]{32}$') 'The key id is wrong.'
    $null = New-EiscBackupKeyFile (Join-Path $work 'other.key')
    $other = Read-EiscBackupKey (Join-Path $work 'other.key')
    Assert-That ($other.Id -ne $key.Id) 'Two keys have the same id.'
    $acl = Get-Acl -LiteralPath $keyPath
    Assert-That ($acl.AreAccessRulesProtected -and @($acl.Access).Count -eq 1) 'The key file is readable by other accounts.'

    # Round trips across block boundaries, with a sentinel that must not appear in the encrypted file.
    $sentinel = [Text.Encoding]::ASCII.GetBytes('SYNTHETIC-CHILD-Esme-Invented-2025-03-04')
    foreach ($size in @(0, 1, 15, 16, 17, 4096, (1MB + 3))) {
        $plain = New-Object byte[] $size
        (New-Object Random $size).NextBytes($plain)
        if ($size -ge $sentinel.Length) { [Array]::Copy($sentinel, 0, $plain, 0, $sentinel.Length) }
        $source = Join-Path $work "plain-$size.bin"; $sealed = "$source.enc"; $opened = "$source.out"
        [IO.File]::WriteAllBytes($source, $plain)
        Protect-EiscBackupFile $key $source $sealed
        $bytes = [IO.File]::ReadAllBytes($sealed)
        Assert-That ($bytes.Length -eq 24 + 16 + 16 * ([Math]::Floor($size / 16) + 1) + 32) "The encrypted size is wrong for $size bytes."
        Assert-That (-not ([Text.Encoding]::ASCII.GetString($bytes).Contains('SYNTHETIC-CHILD'))) 'The encrypted file holds plain text.'
        Assert-That ((Get-EiscBackupFileKeyId $sealed) -eq $key.Id) 'The encrypted file does not name its key.'
        Unprotect-EiscBackupFile $key $sealed $opened
        Assert-That ((Get-FileHash $opened).Hash -eq (Get-FileHash $source).Hash) "A $size-byte file did not round-trip."
        Assert-Refused { Unprotect-EiscBackupFile $other $sealed "$opened.other" } 'was encrypted with key' 'Another key opened the file.'
        Assert-That (-not (Test-Path -LiteralPath "$opened.other")) 'A refused file left plain text behind.'
    }

    # One changed byte anywhere is refused, and nothing is written.
    $sealed = Join-Path $work 'plain-4096.bin.enc'
    foreach ($offset in @(30, 100, -1)) {
        $bytes = [IO.File]::ReadAllBytes($sealed)
        $at = if ($offset -lt 0) { $bytes.Length + $offset } else { $offset }
        $bytes[$at] = $bytes[$at] -bxor 1
        $changed = Join-Path $work "changed-$at.enc"
        [IO.File]::WriteAllBytes($changed, $bytes)
        Assert-Refused { Unprotect-EiscBackupFile $key $changed "$changed.out" } 'changed or damaged' "A change at byte $at was accepted."
        Assert-That (-not (Test-Path -LiteralPath "$changed.out")) 'A changed file left plain text behind.'
    }
    Assert-Refused { Unprotect-EiscBackupFile $key (Join-Path $work 'plain-16.bin') (Join-Path $work 'x.out') } 'Not an encrypted' 'A plain file was taken as encrypted.'

    # The key must be apart from the backups.
    $env:EISC_BACKUP_KEY = $null
    Assert-That ($null -eq (Resolve-EiscBackupKey '' (Join-Path $work 'backups'))) 'A key was found where none was given.'
    Assert-That ((Resolve-EiscBackupKey $keyPath (Join-Path $work 'backups')).Id -eq $key.Id) 'The key was not found.'
    Assert-Refused { Resolve-EiscBackupKey $keyPath (Join-Path $work 'keys') } 'inside the backup folder' 'A key inside the backup folder was accepted.'
    $env:EISC_BACKUP_KEY = $keyPath
    Assert-That ((Resolve-EiscBackupKey '' (Join-Path $work 'backups')).Id -eq $key.Id) 'EISC_BACKUP_KEY was not used.'
    $env:EISC_BACKUP_KEY = $null
    Set-Content -LiteralPath (Join-Path $work 'broken.key') -Value '{"schema":"eisc.backup-key.v1","keyId":"00","key":"AAAA"}'
    Assert-Refused { Read-EiscBackupKey (Join-Path $work 'broken.key') } 'not an EISC backup key' 'A broken key file was read.'

    $disk = Get-EiscDiskEncryption $work
    Assert-That ($disk.bitlocker -in @('not_available', 'on', 'off', 'encrypting', 'decrypting', 'suspended', 'unknown')) 'The disk check gave no answer.'
    Write-Output "M27_BACKUP_ENCRYPTION_PASS DISK=$($disk.drive)=$($disk.bitlocker)"
}
finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
