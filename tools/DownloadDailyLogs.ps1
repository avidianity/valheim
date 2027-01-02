[CmdletBinding()]
param(
    [ValidatePattern('^[0-9]{4}-[0-9]{2}-[0-9]{2}$')][string]$Date=[datetime]::UtcNow.ToString('yyyy-MM-dd',[cultureinfo]::InvariantCulture),
    [ValidateRange(1,30)][int]$Days=1,
    [Parameter(Mandatory=$true)][string]$Destination,
    [string]$LocalSource,
    [string]$FtpHost=$env:VALHEIM_FTP_HOST,
    [int]$FtpPort=21,
    [string]$RemoteRoot='/BepInEx/logs/ValheimQoL',
    [System.Management.Automation.PSCredential]$Credential,
    [string]$ConfigPath,
    [switch]$UseSsl,
    [switch]$GenerateReport,
    [switch]$DryRun
)
$ErrorActionPreference='Stop'
$arguments=$PSBoundParameters

function Read-FtpConfig {
    $config=@{host=$null;port=$null;remoteRoot=$null;useSsl=$false;user=$null;password=$null}
    if ($ConfigPath) {
        $json=Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($property in $json.PSObject.Properties) { $config[$property.Name]=$property.Value }
    }
    $config
}

function Get-FtpSsl($Config) {
    if ($arguments.ContainsKey('UseSsl')) { return [bool]$UseSsl }
    $value=$env:VALHEIM_FTP_SSL
    if (!$value) { $value=$Config.useSsl }
    switch ($value) {
        { $_ -in '1','true','yes','on' } { return $true }
        { $_ -in '0','false','no','off' } { return $false }
        default { throw 'Invalid FTP SSL setting.' }
    }
}

function Get-FtpSettings {
    $config=Read-FtpConfig
    $server=$FtpHost
    if (!$server) { $server=$config.host }
    if (!$server) { throw 'Missing FTP host. Supply -FtpHost or -LocalSource.' }
    if ([uri]::CheckHostName($server) -eq 'Unknown') { throw 'Invalid FTP host.' }
    $port=$FtpPort
    $root=$RemoteRoot
    if (!$arguments.ContainsKey('FtpPort')) { $port=@($env:VALHEIM_FTP_PORT,$config.port,$port).Where({$_},'First')[0] }
    if (!$arguments.ContainsKey('RemoteRoot')) { $root=@($env:VALHEIM_FTP_ROOT,$config.remoteRoot,$root).Where({$_},'First')[0] }
    $login=Get-FtpLogin $config
    $path=('/'+$root.Trim('/')).TrimEnd('/')+'/'
    $builder=[UriBuilder]::new('ftp',$server,[int]$port,$path)
    @{Root=$builder.Uri; Login=$login; Ssl=Get-FtpSsl $config}
}

function Get-FtpLogin($Config) {
    if ($Credential) { return $Credential.GetNetworkCredential() }
    if ($env:VALHEIM_FTP_USER -and $env:VALHEIM_FTP_PASS) {
        return [Net.NetworkCredential]::new($env:VALHEIM_FTP_USER,$env:VALHEIM_FTP_PASS)
    }
    if ($Config.user -and $Config.password) { return [Net.NetworkCredential]::new($Config.user,$Config.password) }
    throw 'Missing FTP credentials. Supply -Credential, FTP environment variables or -ConfigPath.'
}

function New-FtpRequest($Relative,$Method) {
    $uri=[uri]::new($settings.Root,$Relative)
    $request=[Net.FtpWebRequest][Net.WebRequest]::Create($uri)
    $request.Method=$Method
    $request.Credentials=$settings.Login
    $request.UsePassive=$true
    $request.EnableSsl=$settings.Ssl
    $request.UseBinary=$true
    $request.KeepAlive=$false
    $request.Timeout=30000
    $request.ReadWriteTimeout=60000
    $request
}

function Open-FtpResponse($Relative,$Method) {
    $request=New-FtpRequest $Relative $Method
    $request.GetResponse()
}

function Convert-Listing($Line) {
    # UNIX LIST and IIS/DOS LIST. Preserve the entire filename, including spaces.
    $unix='^-\S+\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(?:\S+\s+\d+\s+(?:\d+:\d+|\d{4})|\d{4}-\d\d-\d\d\s+\d+:\d+(?::\d+)?)\s+(.+)$'
    $dos='^\d+[-/]\d+[-/]\d+\s+\d+:\d+(?::\d+)?\s*(?:AM|PM)?\s+(\d+)\s+(.+)$'
    if ($Line -match $unix -or $Line -match $dos) {
        [pscustomobject]@{Name=$Matches[2]; Length=[long]$Matches[1]}
    }
}

function Test-ManagedName([string]$Name) {
    $Name -match '\A(?:summary(?:\.[0-9a-f]{32})?\.json|(?:server|local|player-[0-9]+)(?:\.[0-9]+)?\.jsonl)\z'
}

function Get-DayFiles($Day) {
    if ($LocalSource) {
        $folder=Join-Path $LocalSource $Day
        if (Test-Path -LiteralPath $folder -PathType Container) {
            Get-ChildItem -LiteralPath $folder -File -Attributes !ReparsePoint
        }
        return
    }
    try { $response=Open-FtpResponse "$Day/" ([Net.WebRequestMethods+Ftp]::ListDirectoryDetails) }
    catch [Net.WebException] {
        $failed=$_.Exception.Response -as [Net.FtpWebResponse]
        if (!$failed) { throw }
        try {
            if ($failed.StatusCode -eq [Net.FtpStatusCode]::ActionNotTakenFileUnavailable) { return }
            throw
        } finally { $failed.Dispose() }
    }
    try {
        $reader=[IO.StreamReader]::new($response.GetResponseStream())
        try { while (!$reader.EndOfStream) { Convert-Listing $reader.ReadLine() } }
        finally { $reader.Dispose() }
    } finally { $response.Dispose() }
}

function Save-LogFile($Day,$File,$Target) {
    if ($LocalSource) {
        $share=[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
        $source=[IO.FileStream]::new($File.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,$share)
        try {
            $output=[IO.File]::Open($Target,[IO.FileMode]::CreateNew)
            try { $source.CopyTo($output) }
            finally { $output.Dispose() }
        } finally { $source.Dispose() }
        return
    }
    $response=Open-FtpResponse "$Day/$($File.Name)" ([Net.WebRequestMethods+Ftp]::DownloadFile)
    try {
        $output=[IO.File]::Open($Target,[IO.FileMode]::CreateNew)
        try { $response.GetResponseStream().CopyTo($output) }
        finally { $output.Dispose() }
    } finally { $response.Dispose() }
}

function Sync-LogFile($Day,$Folder,$File) {
    $target=Join-Path $Folder $File.Name
    $existing=[IO.FileInfo]::new($target)
    if ($existing.Exists -and $File.Name -match '\.[0-9]+\.jsonl$' -and $existing.Length -eq $File.Length) {
        $result.SkippedFiles++
        return
    }
    $result.DownloadedFiles++
    if ($DryRun) { $result.Bytes+=$File.Length; return }
    $temp=Join-Path $Folder ([IO.Path]::GetRandomFileName())
    try {
        Save-LogFile $Day $File $temp
        $result.Bytes+=[IO.FileInfo]::new($temp).Length
        if ($existing.Exists) { [IO.File]::Replace($temp,$target,[NullString]::Value) }
        else { [IO.File]::Move($temp,$target) }
    } finally { [IO.File]::Delete($temp) }
}

function Sync-Day($Day) {
    $result.Dates+=$Day
    $folder=Join-Path $archive $Day
    $files=@(Get-DayFiles $Day | Where-Object { Test-ManagedName $_.Name })
    if (!$files.Count) { return }
    if (!$DryRun) { $null=[IO.Directory]::CreateDirectory($folder) }
    foreach ($file in $files) { Sync-LogFile $Day $folder $file }
    if ($DryRun -or !$GenerateReport) { return }
    $html=Join-Path $folder 'daily-report.html'
    $json=Join-Path $folder 'daily-report.json'
    $null=& "$PSScriptRoot\DailyLogReport.ps1" -Directory $folder -HtmlOut $html -JsonOut $json
    $result.Reports+=$html,$json
}

$end=[datetime]::ParseExact($Date,'yyyy-MM-dd',[cultureinfo]::InvariantCulture)
$archive=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (!$LocalSource) { $settings=Get-FtpSettings }
$result=[pscustomobject]@{Dates=@(); DownloadedFiles=0; SkippedFiles=0; Bytes=0L; Reports=@()}
for ($offset=0; $offset -lt $Days; $offset++) {
    Sync-Day ($end.AddDays(-$offset).ToString('yyyy-MM-dd',[cultureinfo]::InvariantCulture))
}
$result
