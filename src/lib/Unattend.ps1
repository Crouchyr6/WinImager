# Unattend-Rendering. EIGENSTAENDIG (keine Abhaengigkeit zu anderen lib-Dateien),
# weil dieselbe Datei im WinPE-Wrapper (boot.wim) und im Build verwendet wird.

# Generischer Installationsschluessel fuer Windows 11/10 Pro (kein Lizenzschluessel). Rueckfall fuer Medien ohne productKey.key
# in der runtime.json (aeltere Builds); neue Builds legen den zur Edition passenden Schluessel dort ab (siehe WindowsEditions.cs).
# [pruefen] Aktivierung auf OEM-Geraeten ueber Firmware-Key auf echter Hardware verifizieren.
$script:GenericProKey = 'VK7JG-NPHTM-C97JM-9MPGT-3V66T'

function ConvertTo-UnattendPassword {
    # Die Unattend "verschleiert" Passwoerter nur: Base64(UTF-16LE(Passwort + Suffix)). KEIN Schutz.
    param([Parameter(Mandatory)][string]$Plain, [ValidateSet('Password', 'AdministratorPassword')][string]$Kind = 'Password')
    [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($Plain + $Kind))
}

function New-RandomPassword {
    # Kryptografisch zufaelliges Passwort; ohne verwechselbare Zeichen; mind. je ein Zeichen jeder Klasse.
    param([ValidateRange(12, 64)][int]$Length = 20)
    $sets = @('ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '!#$%&*+-=?@')
    $all = ($sets -join '')
    $rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
    $pick = {
        param([string]$chars)
        $b = New-Object byte[] 4
        do { $rng.GetBytes($b); $v = [BitConverter]::ToUInt32($b, 0) } while ($v -ge ([uint32]::MaxValue - ([uint32]::MaxValue % [uint32]$chars.Length)))
        $chars[[int]($v % [uint32]$chars.Length)]
    }
    $chars = New-Object System.Collections.Generic.List[char]
    foreach ($s in $sets) { $chars.Add((& $pick $s)) }
    while ($chars.Count -lt $Length) { $chars.Add((& $pick $all)) }
    # Fisher-Yates
    for ($i = $chars.Count - 1; $i -gt 0; $i--) {
        $b = New-Object byte[] 4; $rng.GetBytes($b)
        $j = [int]([BitConverter]::ToUInt32($b, 0) % [uint32]($i + 1))
        $t = $chars[$i]; $chars[$i] = $chars[$j]; $chars[$j] = $t
    }
    $rng.Dispose()
    -join $chars
}

function Test-PasswordComplexity {
    [Diagnostics.CodeAnalysis.SuppressMessage('PSAvoidUsingPlainTextForPassword', '', Justification = 'WinPE-Laufzeit: Passwort existiert nur kurz im Speicher, wird nie gespeichert oder protokolliert.')]
    param([string]$Password)
    if (-not $Password -or $Password.Length -lt 8) { return $false }
    $classes = 0
    if ($Password -cmatch '[A-Z]') { $classes++ }
    if ($Password -cmatch '[a-z]') { $classes++ }
    if ($Password -match '\d') { $classes++ }
    if ($Password -match '[^A-Za-z0-9]') { $classes++ }
    $classes -ge 3
}

function Get-PartitionPlanMb {
    # EFI + MSR + Windows (fix) + Recovery (Rest). Windows-Groesse = Platte - Rest - 4 MB Reserve.
    param([Parameter(Mandatory)][int64]$DiskSizeMb, [int]$EfiMb = 260, [int]$RecoveryMb = 1000, [int]$MsrMb = 16)
    $win = $DiskSizeMb - $EfiMb - $MsrMb - $RecoveryMb - 4
    if ($win -lt 20000) { throw "Platte zu klein ($DiskSizeMb MB): Windows-Partition waere nur $win MB." }
    [pscustomobject]@{ EfiMb = $EfiMb; MsrMb = $MsrMb; WindowsMb = $win; RecoveryMb = $RecoveryMb }
}

function ConvertTo-XmlText {
    param([string]$Text)
    [System.Security.SecurityElement]::Escape($Text)
}

function New-UnattendProductKeyBlock {
    # generic (frueher generic-pro): der beim Build zur Edition ermittelte Schluessel (-Key); ohne -Key der Pro-Schluessel (alte Medien).
    param([ValidateSet('none', 'generic', 'generic-pro')][string]$Mode, [string]$Key = '')
    if ($Mode -eq 'none') { return '' }
    $k = if ($Key) { $Key.Trim().ToUpperInvariant() } else { $script:GenericProKey }
    if ($k -notmatch '^[0-9A-Z]{5}(-[0-9A-Z]{5}){4}$') { throw 'Ungueltiger Produktschluessel in der Laufzeitkonfiguration.' }
    "<ProductKey><Key>$k</Key><WillShowUI>OnError</WillShowUI></ProductKey>"
}

function Get-SetupUiLanguage {
    # Sprache der Setup-Oberflaeche: muss in der boot.wim vorhanden sein. Der Build legt sie als languages.setupUi ab;
    # alte Medien ohne den Wert nutzen wie bisher die Basissprache.
    param($Runtime)
    $s = [string]$Runtime.languages.setupUi
    if ($s) { $s } else { [string]$Runtime.languages.base }
}

function New-UnattendDriverBlock {
    # Offline-Treiberinjektion (offlineServicing) von einem Pfad auf dem Installationsmedium.
    param([string]$DriverPath)
    if (-not $DriverPath) { return '' }
    $p = ConvertTo-XmlText $DriverPath
    @"
<settings pass="offlineServicing">
    <component name="Microsoft-Windows-PnpCustomizationsNonWinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <DriverPaths>
        <PathAndCredentials wcm:action="add" wcm:keyValue="1"><Path>$p</Path></PathAndCredentials>
      </DriverPaths>
    </component>
  </settings>
"@
}

function ConvertTo-JoinAccount {
    # Zerlegt die Eingabe des Technikers ("user", "DOMAIN\user" oder "user@domain") in Domaene und Benutzername (rein).
    # Ohne Domaenenangabe gilt -DefaultDomain. Leere/unbrauchbare Eingabe -> $null.
    param([string]$InputText, [Parameter(Mandatory)][string]$DefaultDomain)
    $t = ([string]$InputText).Trim()
    if (-not $t) { return $null }
    $domain = $DefaultDomain; $user = $t
    if ($t.Contains('\')) { $i = $t.IndexOf('\'); $domain = $t.Substring(0, $i); $user = $t.Substring($i + 1) }
    elseif ($t.Contains('@')) { $i = $t.LastIndexOf('@'); $user = $t.Substring(0, $i); $domain = $t.Substring($i + 1) }
    if (-not $user.Trim() -or -not $domain.Trim()) { return $null }
    [pscustomobject]@{ Domain = $domain.Trim(); Username = $user.Trim() }
}

function Get-ComputerNameFromSerial {
    # Computername aus Praefix + Seriennummer (rein): nur A-Z, 0-9, -; max. 15 Zeichen (bei Platzmangel zaehlt das Ende der Seriennummer);
    # nicht nur Ziffern. Platzhalter-Seriennummern der Hersteller ("To Be Filled By O.E.M." u. a.) -> '' (dann vergibt Windows den Namen).
    param([string]$Serial, [string]$Prefix = '')
    $s = ([string]$Serial -replace '[^A-Za-z0-9]', '').ToUpperInvariant()
    $p = ([string]$Prefix -replace '[^A-Za-z0-9-]', '').ToUpperInvariant()
    if (-not $s -or $s -match '^(TOBEFILLED.*|DEFAULTSTRING|NONE|NOTSPECIFIED|SYSTEMSERIAL.*|NA|0+)$') { return '' }
    $room = 15 - $p.Length
    if ($room -lt 1) { return '' }
    if ($s.Length -gt $room) { $s = $s.Substring($s.Length - $room) }
    $name = $p + $s
    if ($name -match '^\d+$' -or $name.StartsWith('-') -or $name.EndsWith('-')) { return '' }
    $name
}

function New-UnattendComputerNameBlock {
    # <ComputerName> fuer den specialize-Pass (leer = Windows vergibt den Namen).
    param([string]$Name)
    if (-not $Name) { return '' }
    if ($Name -notmatch '^[A-Za-z0-9-]{1,15}$') { throw "Ungueltiger Computername: '$Name'." }
    "<ComputerName>$Name</ComputerName>"
}

function New-UnattendDomainJoinBlock {
    [Diagnostics.CodeAnalysis.SuppressMessage('PSAvoidUsingPlainTextForPassword', '', Justification = 'WinPE-Laufzeit: Die Unattend verlangt das Join-Kennwort im Klartext; es steht nur in der kurzlebigen unattend.runtime.xml im RAM der WinPE und wird nie protokolliert.')]
    # Komponente Microsoft-Windows-UnattendedJoin (specialize): tritt der Domaene mit dem Konto des Technikers bei.
    # Ohne Domaene, Konto oder Kennwort -> '' (kein Join). Alle Werte werden XML-escaped.
    param([string]$Domain, [string]$Ou = '', [string]$CredentialDomain = '', [string]$Username, [string]$PlainPassword)
    if (-not $Domain -or -not $Username -or -not $PlainPassword) { return '' }
    $cd = if ($CredentialDomain) { $CredentialDomain } else { $Domain }
    $ouXml = if ($Ou) { "<MachineObjectOU>$(ConvertTo-XmlText $Ou)</MachineObjectOU>" } else { '' }
    @"
<component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <Identification>
        <Credentials>
          <Domain>$(ConvertTo-XmlText $cd)</Domain>
          <Username>$(ConvertTo-XmlText $Username)</Username>
          <Password>$(ConvertTo-XmlText $PlainPassword)</Password>
        </Credentials>
        <JoinDomain>$(ConvertTo-XmlText $Domain)</JoinDomain>
        $ouXml
      </Identification>
    </component>
"@
}

function Resolve-UnattendTemplate {
    # Ersetzt {{NAME}}-Platzhalter. Werte werden XML-escaped, ausser Schluessel auf _BLOCK (fertiges XML).
    # Bricht ab, wenn ein Platzhalter ohne Wert bleibt, und prueft das Ergebnis auf gueltiges XML.
    param([Parameter(Mandatory)][string]$Template, [Parameter(Mandatory)][hashtable]$Values)
    $out = $Template
    foreach ($k in $Values.Keys) {
        $v = [string]$Values[$k]
        if ($k -notmatch '_BLOCK$') { $v = ConvertTo-XmlText $v }
        $out = $out.Replace('{{' + $k + '}}', $v)
    }
    $left = [regex]::Matches($out, '\{\{[A-Z0-9_]+\}\}') | ForEach-Object { $_.Value } | Select-Object -Unique
    if ($left) { throw ("Unaufgeloeste Platzhalter in der Unattend: " + ($left -join ', ')) }
    $xml = New-Object System.Xml.XmlDocument
    $xml.LoadXml($out)   # wirft bei ungueltigem XML
    $out
}

function Get-UnattendValues {
    [Diagnostics.CodeAnalysis.SuppressMessage('PSAvoidUsingPlainTextForPassword', '', Justification = 'Wird sofort verschleiert (Base64); Klartext nur im RAM des WinPE.')]
    # Baut die Platzhalterwerte aus Laufzeitkonfiguration + Entscheidungen des Wrappers.
    # Das Klartextpasswort wird nur hier verschleiert und nirgends protokolliert.
    param(
        [Parameter(Mandatory)]$Runtime,
        [Parameter(Mandatory)][int]$DiskNumber,
        [Parameter(Mandatory)][int64]$DiskSizeMb,
        [Parameter(Mandatory)][string]$PlainPassword,
        [string]$DriverPath = '',
        [string]$ComputerName = '',
        [string]$JoinDomain = '',
        [string]$JoinUser = '',
        [string]$JoinPlainPassword = ''
    )
    $plan = Get-PartitionPlanMb -DiskSizeMb $DiskSizeMb -EfiMb ([int]$Runtime.disk.efiMb) -RecoveryMb ([int]$Runtime.disk.recoveryMb)
    $lc = [string]$Runtime.languages.base
    $b = { param($x) if ($x) { 'true' } else { 'false' } }
    # Domaenen-Join nur, wenn im Medium aktiviert UND der Techniker Konto + Kennwort eingegeben hat (sonst manueller Join).
    $dj = $Runtime.domainJoin
    $join = ''
    if ($dj -and $dj.enabled -and $JoinUser -and $JoinPlainPassword) {
        $join = New-UnattendDomainJoinBlock -Domain ([string]$dj.name) -Ou ([string]$dj.ou) -CredentialDomain $JoinDomain -Username $JoinUser -PlainPassword $JoinPlainPassword
    }
    @{
        DISK_ID           = $DiskNumber
        EFI_MB            = $plan.EfiMb
        MSR_MB            = $plan.MsrMb
        WINDOWS_MB        = $plan.WindowsMb
        RECOVERY_MB       = $plan.RecoveryMb
        UI_LANGUAGE       = $lc
        SETUP_UI_LANGUAGE = (Get-SetupUiLanguage -Runtime $Runtime)
        INPUT_LOCALE      = [string]$Runtime.languages.inputLocale
        TIME_ZONE         = [string]$Runtime.languages.timeZone
        ACCOUNT_NAME      = [string]$Runtime.account.name
        PASSWORD_B64      = (ConvertTo-UnattendPassword -Plain $PlainPassword -Kind Password)
        LOGON_COUNT       = [int]$Runtime.account.autoLogonCount
        HIDE_EULA         = (& $b $Runtime.oobe.hideEula)
        HIDE_NETWORK      = (& $b $Runtime.oobe.hideNetwork)
        HIDE_ACCOUNT      = (& $b $Runtime.oobe.hideAccount)
        PROTECT_YOUR_PC   = $(if ($Runtime.oobe.hidePrivacy) { 3 } else { 1 })
        PRODUCTKEY_BLOCK  = (New-UnattendProductKeyBlock -Mode ([string]$Runtime.productKey.mode) -Key ([string]$Runtime.productKey.key))
        DRIVER_BLOCK      = (New-UnattendDriverBlock -DriverPath $DriverPath)
        COMPUTERNAME_BLOCK = (New-UnattendComputerNameBlock -Name $ComputerName)
        JOIN_BLOCK        = $join
        AUTOLOGON_DOMAIN_BLOCK = $(if ($join) { '<Domain>.</Domain>' } else { '' })   # lokales Konto auf einem beigetretenen Geraet ('.' = dieser Computer) [unverifiziert]
    }
}
