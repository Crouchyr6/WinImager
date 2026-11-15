#Requires -Modules Pester
# Pester-5-Tests fuer die plattformunabhaengige Logik (laufen auch unter PowerShell 7 auf Linux).
# NICHT abgedeckt (braucht Windows/ADK/Hyper-V): DISM, oscdimg, WinPE-Start, Setup -> siehe tests\Test-HyperV.ps1.

# Globale Testzustandsvariablen sind noetig: gemockte Funktionen, die vom Wrapper-Skript aufgerufen werden, sehen $script: des Aufrufers.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidGlobalVars', '')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Testwerte')]
param()

BeforeAll {
    $script:Root = Split-Path -Parent $PSScriptRoot
    Import-Module (Join-Path $script:Root 'src\WinImager.psm1') -Force
    $script:Fixtures = Join-Path $PSScriptRoot 'fixtures'
}

Describe 'Konfiguration' {
    It 'Defaults sind gueltig' {
        $errs = @(Test-WinImagerConfig -Config (Get-WinImagerDefaultConfig))
        $errs | Should -BeNullOrEmpty
    }
    It 'Beispielkonfiguration im Repo ist gueltig' {
        $c = Read-WinImagerConfig -Path (Join-Path $script:Root 'config\build.config.example.json')
        @(Test-WinImagerConfig -Config $c) | Should -BeNullOrEmpty
    }
    It 'Nutzerwerte ueberschreiben Defaults, Rest bleibt' {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('cfg-' + [guid]::NewGuid() + '.json')
        '{ "languages": { "base": "de-DE", "additional": ["en-US","fr-FR"] }, "iso": { "label": "X_1" } }' | Set-Content $tmp
        $c = Read-WinImagerConfig -Path $tmp
        Remove-Item $tmp
        $c.languages.additional.Count | Should -Be 2
        $c.iso.label | Should -Be 'X_1'
        $c.iso.splitWim | Should -Be 'auto'
        $c.account.name | Should -Be 'WinImagerSetup'
    }
    It 'Domaenen-Join ist standardmaessig aus; ISO-Erkennung ebenso' {
        $c = Get-WinImagerDefaultConfig
        $c.phase2.enabled | Should -BeFalse
        $c.source.autoDetect | Should -BeFalse
        @($c.source.autoDetectFolders).Count | Should -Be 0
    }
    It 'Domaenen-Join: aktiviert verlangt mode=domain und eine gueltige Domaene' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.enabled = $true
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'phase2.mode ist none'
        $c.phase2.mode = 'domain'
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'phase2.domain.name'
        $c.phase2.domain.name = 'corp.example.com'
        @(Test-WinImagerConfig -Config $c) | Should -BeNullOrEmpty
        $c.phase2.domain.ou = 'OU=Clients,DC=corp,DC=example,DC=com'
        @(Test-WinImagerConfig -Config $c) | Should -BeNullOrEmpty
        $c.phase2.domain.ou = 'Clients'
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'phase2.domain.ou'
    }
    It 'Domaenen-Join: Entra wird abgelehnt, ausgeschaltet bleibt alles gueltig' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.enabled = $true; $c.phase2.mode = 'entra'
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'Entra'
        $c.phase2.enabled = $false; $c.phase2.mode = 'domain'; $c.phase2.domain.name = 'kaputt'
        @(Test-WinImagerConfig -Config $c) | Should -BeNullOrEmpty   # ausgeschaltet: Domaene wird nicht geprueft
    }
    It 'Domaenen-Join: Zugangsdaten-Schluessel in phase2.domain werden abgelehnt' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.domain['password'] = 'x'
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'phase2.domain.password'
    }
    It 'Domaenen-Join: Praefix und Namensmodus werden geprueft' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.domain.computerNamePrefix = 'zu-langer-prefix!'; $c.phase2.domain.computerNameMode = 'zufall'
        $e = (@(Test-WinImagerConfig -Config $c) -join ' ')
        $e | Should -Match 'computerNamePrefix'; $e | Should -Match 'computerNameMode'
    }
    It 'Domaenen- und OU-Pruefung' {
        foreach ($ok in 'corp.example.com', 'a-b.example.org', 'ad.corp.local') { Test-DomainName $ok | Should -BeTrue -Because "Eingabe '$ok'" }
        foreach ($bad in '', 'corp', 'corp..com', '-a.example.com', 'a.b', 'corp.example.com/x') { Test-DomainName $bad | Should -BeFalse -Because "Eingabe '$bad'" }
        Test-DistinguishedName 'OU=Clients,OU=Berlin,DC=corp,DC=example,DC=com' | Should -BeTrue
        Test-DistinguishedName 'CN=Computers,DC=corp,DC=local' | Should -BeTrue
        foreach ($bad in '', 'Clients', 'OU=,DC=x', 'OU=a,,DC=x') { Test-DistinguishedName $bad | Should -BeFalse -Because "Eingabe '$bad'" }
    }
    It 'Domaenen-Join: phase2.enabled muss ein Boolean sein' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.enabled = 'false'
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'phase2.enabled muss'
    }
    It 'ISO-Erkennung: autoDetect muss ein Boolean sein' {
        $c = Get-WinImagerDefaultConfig; $c.source.autoDetect = 'ja'
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'source.autoDetect'
    }
    It 'lehnt Server-/Zugangsdaten in Programm-Argumenten ab' {
        foreach ($bad in '/S /ServerAddress=example', '/S /Token=abc', 'PASSWORD=x', '/Server=a', 'LICENSEKEY=1') {
            $c = Get-WinImagerDefaultConfig; $c.software.items[0].args = $bad
            (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'args' -Because $bad
        }
    }
    It 'lehnt reservierte Kontonamen und Passwortquelle "build-time" ab' {
        $c = Get-WinImagerDefaultConfig; $c.account.name = 'Administrator'; $c.account.passwordSource = 'build-time'
        $e = (@(Test-WinImagerConfig -Config $c) -join ' ')
        $e | Should -Match 'reserviert'
        $e | Should -Match 'passwordSource'
    }
    It 'erkennt doppelte Modell-IDs und fehlende Muster' {
        $c = Get-WinImagerDefaultConfig
        $c.drivers.models = @([ordered]@{ id = 'A'; match = @('x'); path = 'A' }, [ordered]@{ id = 'a'; match = @(); path = 'B' })
        $e = (@(Test-WinImagerConfig -Config $c) -join ' ')
        $e | Should -Match 'doppelt'
        $e | Should -Match 'match'
    }
    It 'meldet unbekannte Schluessel' {
        $c = Get-WinImagerDefaultConfig; $c.source['foo'] = 1
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'source.foo'
    }
    It 'Speichern und Laden ergibt dieselbe Konfiguration (Roundtrip)' {
        $c = Get-WinImagerDefaultConfig
        $c.drivers.models = @([ordered]@{ id = 'M1'; match = @('Model 1', 'Model 1b'); path = 'M1' })
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('rt-' + [guid]::NewGuid() + '.json')
        Save-WinImagerConfig -Config $c -Path $tmp
        $back = Read-WinImagerConfig -Path $tmp
        Remove-Item $tmp
        $back.drivers.models.Count | Should -Be 1
        @($back.drivers.models[0].match).Count | Should -Be 2
        @($back.languages.additional) | Should -Be @('en-US')
    }
}

Describe 'Logging und Schwaerzung' {
    It 'maskiert Passwort-Muster und Base64-Werte' {
        (Protect-LogText 'password=Geheim123 und <Value>QQBiAGMAZABlAGYAZwBoAA==</Value>') | Should -Not -Match 'Geheim123|QQBiAGMA'
    }
    It 'maskiert registrierte Geheimnisse' {
        Add-LogSecret 'MeinTopSecretWert'
        (Protect-LogText 'Wert ist MeinTopSecretWert ok') | Should -Not -Match 'MeinTopSecretWert'
    }
}

Describe 'Unattend' {
    BeforeAll {
        $script:Rt = ConvertFrom-Json (Get-Content (Join-Path $script:Root 'config\build.config.example.json') -Raw)
        $script:Tpl = Get-Content (Join-Path $script:Root 'src\templates\unattend.template.xml') -Raw
        $script:Rt = New-RuntimeConfig -Config (Read-WinImagerConfig -Path (Join-Path $script:Root 'config\build.config.example.json'))
        $script:Rt = ConvertFrom-Json ($script:Rt | ConvertTo-Json -Depth 8)
    }
    It 'Passwort wird als Base64(UTF-16LE(pw+Suffix)) verschleiert' {
        $b = ConvertTo-UnattendPassword -Plain 'Abc123!x'
        [System.Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($b)) | Should -Be 'Abc123!xPassword'
    }
    It 'Zufallspasswort: Laenge, Klassen, Eindeutigkeit' {
        $p1 = New-RandomPassword -Length 20; $p2 = New-RandomPassword -Length 20
        $p1.Length | Should -Be 20
        Test-PasswordComplexity $p1 | Should -BeTrue
        $p1 | Should -Not -Be $p2
    }
    It 'Partitionsplan: Windows-Partition = Platte - Rest' {
        $p = Get-PartitionPlanMb -DiskSizeMb 512000 -EfiMb 260 -RecoveryMb 1000
        $p.WindowsMb | Should -Be (512000 - 260 - 16 - 1000 - 4)
        { Get-PartitionPlanMb -DiskSizeMb 10000 } | Should -Throw
    }
    It 'rendert gueltiges XML mit Zielplatte, Konto und Treiberpfad' {
        $v = Get-UnattendValues -Runtime $script:Rt -DiskNumber 2 -DiskSizeMb 476940 -PlainPassword 'Abc123!xYz' -DriverPath 'E:\WinImager\Drivers\Latitude-XXXX'
        $xml = Resolve-UnattendTemplate -Template $script:Tpl -Values $v
        $doc = [xml]$xml
        $ns = New-Object System.Xml.XmlNamespaceManager($doc.NameTable); $ns.AddNamespace('u', 'urn:schemas-microsoft-com:unattend')
        $doc.SelectSingleNode('//u:Disk/u:DiskID', $ns).InnerText | Should -Be '2'
        $doc.SelectSingleNode('//u:InstallTo/u:DiskID', $ns).InnerText | Should -Be '2'
        $doc.SelectSingleNode('//u:LocalAccount/u:Name', $ns).InnerText | Should -Be 'WinImagerSetup'
        $doc.SelectSingleNode('//u:Path', $ns).InnerText | Should -Be 'E:\WinImager\Drivers\Latitude-XXXX'
        $doc.SelectSingleNode('//u:HideEULAPage', $ns).InnerText | Should -Be 'true'
        $doc.SelectSingleNode('//u:ProductKey/u:Key', $ns).InnerText | Should -Match '^[A-Z0-9]{5}(-[A-Z0-9]{5}){4}$'
        $xml | Should -Not -Match 'Abc123!xYz'
    }
    It 'laesst ohne Treiber/Key die Bloecke leer und bleibt gueltig' {
        $rt2 = ConvertFrom-Json ($script:Rt | ConvertTo-Json -Depth 8); $rt2.productKey.mode = 'none'
        $v = Get-UnattendValues -Runtime $rt2 -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz'
        $xml = Resolve-UnattendTemplate -Template $script:Tpl -Values $v
        $xml | Should -Not -Match 'PnpCustomizationsNonWinPE'
        $xml | Should -Not -Match '<ProductKey>'
    }
    It 'bricht bei unaufgeloesten Platzhaltern ab' {
        { Resolve-UnattendTemplate -Template '<a>{{FEHLT}}</a>' -Values @{ X = 1 } } | Should -Throw '*FEHLT*'
    }
    It 'escaped XML-Sonderzeichen in Werten' {
        $x = Resolve-UnattendTemplate -Template '<a>{{V}}</a>' -Values @{ V = 'a<b&c' }
        ([xml]$x).a | Should -Be 'a<b&c'
    }
    It 'ISO-Wurzel enthaelt keine autounattend.xml-Vorlage unter diesem Namen' {
        Test-Path (Join-Path $script:Root 'src\templates\autounattend.xml') | Should -BeFalse
    }
}

Describe 'WinPE-Wrapper-Logik' {
    BeforeAll {
        function New-D { param($n, $bus, $gb, $serial = 'SER0000X', $off = $false, $ro = $false) [pscustomobject]@{ Number = $n; BusType = $bus; Size = [int64]$gb * 1GB; FriendlyName = "Disk$n"; SerialNumber = $serial; IsOffline = $off; IsReadOnly = $ro } }
    }
    It 'waehlt die niedrigste interne Platte' {
        $r = Select-TargetDisk -Disks @((New-D 1 'NVMe' 512), (New-D 0 'USB' 64), (New-D 2 'SATA' 1000))
        $r.Selected.Number | Should -Be 1
        $r.Others.Count | Should -Be 1
    }
    It 'waehlt NIE USB, auch wenn es Disk 0 ist' {
        $r = Select-TargetDisk -Disks @((New-D 0 'USB' 256), (New-D 1 'NVMe' 512))
        $r.Selected.Number | Should -Be 1
        ($r.Rejected | Where-Object { $_.Disk.Number -eq 0 }).Reason | Should -Match 'USB'
    }
    It 'schliesst die Medienplatte aus (auch wenn Busart intern aussieht)' {
        $r = Select-TargetDisk -Disks @((New-D 0 'SATA' 256), (New-D 1 'NVMe' 512)) -MediaDiskNumbers @(0)
        $r.Selected.Number | Should -Be 1
    }
    It 'liefert nichts, wenn nur USB/SD/zu kleine/offline Platten da sind' {
        $r = Select-TargetDisk -Disks @((New-D 0 'USB' 256), (New-D 1 'SD' 128), (New-D 2 'NVMe' 32), (New-D 3 'NVMe' 512 -off $true)) -MinDiskGb 60
        $r.Selected | Should -BeNullOrEmpty
        $r.Rejected.Count | Should -Be 4
    }
    It 'akzeptiert Hyper-V-typische Busarten' {
        (Select-TargetDisk -Disks @((New-D 0 'SAS' 127))).Selected.Number | Should -Be 0
        (Select-TargetDisk -Disks @((New-D 0 'Virtual' 127))).Selected.Number | Should -Be 0
    }
    It 'verwirft unbekannte Busarten' {
        (Select-TargetDisk -Disks @((New-D 0 'Weird' 500))).Selected | Should -BeNullOrEmpty
    }
    It 'Bestaetigungstoken: Seriennummer-Suffix oder Wort' {
        Get-ConfirmationToken -Disk (New-D 0 'NVMe' 500 'ab-12 cd34') | Should -Be 'CD34'
        Get-ConfirmationToken -Disk (New-D 0 'NVMe' 500 '') | Should -Be 'LOESCHEN'
        Get-ConfirmationToken -Disk (New-D 0 'NVMe' 500 'SER0000X') -Mode 'type-word' | Should -Be 'LOESCHEN'
    }
    It 'Bestaetigung vergleicht ohne Gross-/Kleinschreibung, aber nicht leer' {
        Test-ConfirmationInput -InputText ' cd34 ' -Expected 'CD34' | Should -BeTrue
        Test-ConfirmationInput -InputText '' -Expected 'CD34' | Should -BeFalse
        Test-ConfirmationInput -InputText 'j' -Expected 'CD34' | Should -BeFalse
    }
    It 'Modellerkennung: laengstes Muster gewinnt, SKU zaehlt, kein Treffer = null' {
        $models = @(
            [pscustomobject]@{ id = 'L55'; match = @('Latitude 55') },
            [pscustomobject]@{ id = 'L5550'; match = @('Latitude 5550', '0C98') },
            [pscustomobject]@{ id = 'P5'; match = @('Precision 5') })
        (Find-DriverModel -Model 'Latitude 5550' -Sku '' -Models $models).id | Should -Be 'L5550'
        (Find-DriverModel -Model 'Dell Foo' -Sku '0C98' -Models $models).id | Should -Be 'L5550'
        (Find-DriverModel -Model 'Virtual Machine' -Sku '' -Models $models) | Should -BeNullOrEmpty
    }
}

Describe 'Updates' {
    It 'Reihenfolge: SSU, LCU (Checkpoint vor neuem LCU), NET, SafeOS, Other' {
        $items = @(
            [pscustomobject]@{ Path = 'x\windows11.0-kb5127648-x64.msu'; Kind = 'LCU' },
            [pscustomobject]@{ Path = 'x\ndp-kb5127690.msu'; Kind = 'NET' },
            [pscustomobject]@{ Path = 'x\windows11.0-kb5043080-x64.msu'; Kind = 'LCU' },
            [pscustomobject]@{ Path = 'x\other.msu'; Kind = 'Other' },
            [pscustomobject]@{ Path = 'x\ssu-kb5000001.msu'; Kind = 'SSU' })
        $o = @(Get-UpdateOrder -Items $items | ForEach-Object { Split-Path -Leaf $_.Path })
        $o[0] | Should -Match 'ssu'
        $o[1] | Should -Match 'kb5043080'
        $o[2] | Should -Match 'kb5127648'
        $o[3] | Should -Match 'ndp'
        $o[4] | Should -Be 'other.msu'
    }
    It 'findet die hoechste RollupFix-Version' {
        $lines = @('Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1.1.0', 'State : Installed', '',
            'Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26200.9711.1.9', 'State : Installed', '',
            'Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26200.9999.1.0', 'State : Superseded')
        Get-RollupFixVersion -Packages (ConvertFrom-DismPackages -Lines $lines) | Should -Be ([version]'26200.9711.1.9')
    }
}

Describe 'DISM-Parser' {
    It 'parst Get-WimInfo und findet Pro exakt (nicht Pro N)' {
        $lines = @('Index : 1', 'Name : Windows 11 Home', 'Size : 18,000,000,000 bytes', 'Version : 10.0.26200',
            '', 'Index : 5', 'Name : Windows 11 Pro', 'Description : Windows 11 Pro', 'Size : 20,123,456,789 bytes', 'Version : 10.0.26200',
            '', 'Index : 6', 'Name : Windows 11 Pro N', 'Version : 10.0.26200')
        $imgs = ConvertFrom-DismWimInfo -Lines $lines
        $imgs.Count | Should -Be 3
        $pro = Find-EditionIndex -Images $imgs -Edition 'Windows 11 Pro'
        $pro.Index | Should -Be 5
        $pro.Build | Should -Be 26200
        { Find-EditionIndex -Images $imgs -Edition 'Windows 11 Enterprise' } | Should -Throw '*nicht im Image*'
    }
    It 'liest Basissprache und Paketversion' {
        ConvertFrom-DismIntl -Lines @('Default system UI language : de-DE', 'x') | Should -Be 'de-DE'
        ConvertFrom-DismPackageInfo -Lines @('Package Identity : Microsoft-Windows-Client-Language-Pack~31bf3856ad364e35~amd64~de-DE~10.0.26200.1') | Should -Be ([version]'10.0.26200.1')
    }
    It 'Versionsvergleich DISM/Image und Build-Match' {
        Test-DismCompatible -DismVersion ([version]'10.0.26200.1') -ImageBuild 26200 | Should -BeTrue
        Test-DismCompatible -DismVersion ([version]'10.0.26100.1') -ImageBuild 26200 | Should -BeFalse
        Test-PackageBuildMatch -PackageVersion ([version]'10.0.26100.1') -ImageBuild 26200 | Should -BeFalse
    }
    It 'Platzpruefung' {
        Test-FreeSpace -FreeBytes (70GB) -NeedGb 60 | Should -BeTrue
        Test-FreeSpace -FreeBytes (10GB) -NeedGb 60 | Should -BeFalse
    }
}

Describe 'Sprachpaket-Plan' {
    It 'ordnet LP vor FoD, Basis zuerst, meldet fehlende Pflichtpakete' {
        $d = Join-Path ([System.IO.Path]::GetTempPath()) ('lp-' + [guid]::NewGuid()); New-Item -ItemType Directory $d | Out-Null
        foreach ($n in 'Microsoft-Windows-Client-Language-Pack_x64_de-de.cab', 'Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~.cab',
            'Microsoft-Windows-Client-Language-Pack_x64_en-us.cab', 'Microsoft-Windows-LanguageFeatures-Basic-en-us-Package~31bf3856ad364e35~amd64~~.cab') { New-Item -ItemType File (Join-Path $d $n) | Out-Null }
        $p = Get-LanguagePackPlan -LpRoot $d -Languages @('de-DE', 'en-US') -Fods @('Basic', 'OCR')
        Remove-Item $d -Recurse -Force
        $p.Missing.Count | Should -Be 0
        $p.Plan[0].Kind | Should -Be 'LanguagePack'; $p.Plan[0].Language | Should -Be 'de-DE'
        $p.Plan[1].Kind | Should -Be 'FoD:Basic'
        $p.Warnings.Count | Should -Be 2   # OCR fehlt fuer beide Sprachen
        $q = Get-LanguagePackPlan -LpRoot ([System.IO.Path]::GetTempPath()) -Languages @('xx-XX') -Fods @()
        $q.Missing.Count | Should -Be 1
    }
}

Describe 'Update Catalog' {
    It 'parst Suchergebnisse und waehlt das neueste kumulative Update ohne Preview' {
        $html = Get-Content (Join-Path $script:Fixtures 'catalog-search.html') -Raw
        $res = ConvertFrom-CatalogSearchHtml -Html $html
        $res.Count | Should -Be 4
        $pick = Select-CatalogUpdate -Results $res -TitleRegex '^\d{4}-\d{2} Cumulative Update for Windows 11'
        $pick.Kb | Should -Be 'KB5127648'
        $pick.UpdateId | Should -Be 'b9a50e37-4f50-4f50-bc24-9e7b1e1d4b70'
        (Select-CatalogUpdate -Results $res -TitleRegex 'Preview' -AllowPreview $false) | Should -BeNullOrEmpty
    }
    It 'zieht Download-URLs und nur Microsoft-Hosts sind erlaubt' {
        $urls = ConvertFrom-CatalogDownloadHtml -Html "downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/x/a.msu'; downloadInformation[0].files[1].url = 'https://evil.example.com/b.msu';"
        $urls.Count | Should -Be 2
        'catalog.sf.dl.delivery.mp.microsoft.com' | Should -Match $script:CatalogAllowedHosts -ErrorAction SilentlyContinue
    }
    It 'Abfrageplan aus der Konfiguration' {
        $plan = Get-CatalogQueryPlan -CatalogConfig (Get-WinImagerDefaultConfig).updates.catalog
        ($plan | ForEach-Object Kind) | Should -Be @('LCU', 'NET', 'SafeOS')
        $plan[0].Query | Should -Match '25H2'
    }
}

Describe 'ISO-Bau' {
    BeforeAll {
        $script:FakeTools = [pscustomobject]@{ Etfsboot = 'C:\Kits\etfsboot.com'; EfisysNP = 'C:\Kits\efisys_noprompt.bin' }
    }
    It 'WIM-Split-Entscheidung' {
        Get-WimSplitDecision -WimSizeBytes (5GB) -Mode auto | Should -BeTrue
        Get-WimSplitDecision -WimSizeBytes (3GB) -Mode auto | Should -BeFalse
        Get-WimSplitDecision -WimSizeBytes (1GB) -Mode always | Should -BeTrue
        Get-WimSplitDecision -WimSizeBytes (9GB) -Mode never | Should -BeFalse
    }
    It 'oscdimg: UDF, BIOS+UEFI, noprompt, Label' {
        $a = Get-OscdimgArguments -Tools $script:FakeTools -MediaDir 'D:\work\media' -IsoPath 'D:\out\x.iso' -Label 'WINIMAGER_W11'
        $a | Should -Contain '-udfver102'
        $a | Should -Contain '-lWINIMAGER_W11'
        ($a -join ' ') | Should -Match 'bootdata:2#p0,e,b"C:\\Kits\\etfsboot.com"#pEF,e,b"C:\\Kits\\efisys_noprompt.bin"'
    }
    It 'ei.cfg je Schluesselmodus' {
        New-EiCfgContent -KeyMode 'generic-pro' | Should -Match 'Professional[\s\S]*Retail'
        New-EiCfgContent -KeyMode 'none' | Should -Match 'OEM'
    }
    It 'Argument-Quoting' {
        Format-NativeArg 'C:\a b\c' | Should -Be '"C:\a b\c"'
        Format-NativeOption '/ImageFile' 'C:\x\y.wim' | Should -Be '/ImageFile:C:\x\y.wim'
        Format-NativeOption '/MountDir' 'C:\a b' | Should -Be '/MountDir:"C:\a b"'
    }
}

Describe 'Payload und Laufzeitkonfiguration (keine Geheimnisse)' {
    It 'payload.json enthaelt nur Dateinamen/Optionen' {
        $c = Get-WinImagerDefaultConfig
        $c.software.items[0].installer = 'C:\geheim\pfad\SetupClient.exe'
        $c.software.items[0].files = @('C:\geheim\pfad\agent-init.dat')
        $j = New-PayloadConfig -Config $c | ConvertTo-Json -Depth 8
        $j | Should -Match 'SetupClient.exe'
        $j | Should -Not -Match 'geheim'
        $j | Should -Not -Match 'agent-init.dat'   # Zusatzdateien werden nur kopiert, ihre Namen stehen nicht im Payload
    }
    It 'runtime.json (boot.wim) enthaelt weder Passwort noch Agent' {
        $j = New-RuntimeConfig -Config (Get-WinImagerDefaultConfig) | ConvertTo-Json -Depth 8
        $j | Should -Not -Match '(?i)password"|agent|SetupClient'
        $j | Should -Match 'random-at-install'
    }
    It 'Phase 2 (Domaenen-Join) ist abschaltbar; aktiv liefert sie nur Ziel und Laufzeit-Abfragen' {
        $off = Get-Phase2Contribution -Config (Get-WinImagerDefaultConfig)
        $off.Enabled | Should -BeFalse; $off.Runtime.enabled | Should -BeFalse
        $c = Get-WinImagerDefaultConfig; $c.phase2.enabled = $true; $c.phase2.mode = 'domain'; $c.phase2.domain.name = 'corp.example.com'
        $on = Get-Phase2Contribution -Config $c
        $on.Enabled | Should -BeTrue; $on.Runtime.enabled | Should -BeTrue; $on.Runtime.name | Should -Be 'corp.example.com'
        $on.RuntimePrompts | Should -Contain 'JoinPassword'
        $c.phase2.mode = 'entra'
        { Get-Phase2Contribution -Config $c } | Should -Throw '*nicht umgesetzt*'
    }
    It 'runtime.json: Domaenen-Join nur mit enabled UND mode=domain, ohne Zugangsdaten' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.mode = 'domain'; $c.phase2.domain.name = 'corp.example.com'
        (New-RuntimeConfig -Config $c).domainJoin.enabled | Should -BeFalse    # enabled=false schaltet aus, auch bei mode=domain
        $c.phase2.enabled = $true
        $rt = New-RuntimeConfig -Config $c
        $rt.domainJoin.enabled | Should -BeTrue
        $j = $rt | ConvertTo-Json -Depth 8
        $j | Should -Match 'corp.example.com'
        $j | Should -Not -Match '(?i)password"|passwort|kennwort|credential'
    }
}

Describe 'ISO-Erkennung' {
    BeforeAll {
        function New-Cand {
            param($Name, $Kind, [int]$Build = 0, $Date = '2026-01-01', [bool]$Edition = $true, $Err = '')
            [pscustomobject]@{ Path = "C:\iso\$Name"; Name = $Name; Kind = $Kind; Build = $Build; LastWriteUtc = [datetime]$Date; HasEdition = $Edition; Languages = @(); Error = $Err }
        }
        function New-DetectRoot {
            $r = Join-Path ([System.IO.Path]::GetTempPath()) ('det-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path (Join-Path (Join-Path $r 'input') 'iso') -Force | Out-Null
            New-Item -ItemType Directory -Path (Join-Path (Join-Path $r 'input') 'langpack') -Force | Out-Null
            $r
        }
    }
    It 'erkennt die Art am Inhalt, nicht am Dateinamen' {
        Get-IsoKind -RelativeFiles @('boot\bcd', 'sources\install.wim', 'setup.exe') | Should -Be 'Windows'
        Get-IsoKind -RelativeFiles @('sources/install.ESD') | Should -Be 'Windows'
        Get-IsoKind -RelativeFiles @('sources\install.swm') | Should -Be 'Windows'
        Get-IsoKind -RelativeFiles @('LanguagesAndOptionalFeatures\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab') | Should -Be 'LanguagePack'
        Get-IsoKind -RelativeFiles @('sources\install.wim', 'x\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab') | Should -Be 'Windows'
        Get-IsoKind -RelativeFiles @('readme.txt', 'tool.cab') | Should -Be 'Unknown'
        Get-IsoKind -RelativeFiles @() | Should -Be 'Unknown'
    }
    It 'waehlt je Art die ISO: hoechster Build mit Edition; Sprach-ISO mit passendem Build' {
        $c = @(
            (New-Cand 'old.iso' 'Windows' 26100), (New-Cand 'new.iso' 'Windows' 26200), (New-Cand 'andere-edition.iso' 'Windows' 26300 -Edition $false),
            (New-Cand 'lp-alt.iso' 'LanguagePack' 26100), (New-Cand 'lp-passt.iso' 'LanguagePack' 26200 '2025-01-01'), (New-Cand 'x.iso' 'Unknown')
        )
        $r = Select-BestIso -Candidates $c
        $r.Windows.Name | Should -Be 'new.iso'
        $r.LanguagePack.Name | Should -Be 'lp-passt.iso'
        ($r.Warnings -join ' ') | Should -Match 'andere-edition.iso'
    }
    It 'bei Gleichstand gewinnt die neueste Datei (mit Hinweis); ohne Treffer bleibt es leer' {
        $r = Select-BestIso -Candidates @((New-Cand 'a.iso' 'Windows' 26200 '2026-01-01'), (New-Cand 'b.iso' 'Windows' 26200 '2026-03-01'))
        $r.Windows.Name | Should -Be 'b.iso'
        ($r.Warnings -join ' ') | Should -Match 'Mehrere'
        $none = Select-BestIso -Candidates @()
        $none.Windows | Should -BeNullOrEmpty; $none.LanguagePack | Should -BeNullOrEmpty
    }
    It 'warnt, wenn die Sprach-ISO nicht zum Build der Windows-ISO passt' {
        $r = Select-BestIso -Candidates @((New-Cand 'w.iso' 'Windows' 26200), (New-Cand 'lp.iso' 'LanguagePack' 26100))
        $r.LanguagePack.Name | Should -Be 'lp.iso'
        ($r.Warnings -join ' ') | Should -Match 'passendem Build'
    }
    It 'Pfade fuer die Konfiguration: relativ mit /, ausserhalb des Projekts unveraendert' {
        $root = Join-Path ([System.IO.Path]::GetTempPath()) 'proj'
        ConvertTo-ConfigPath -Path (Join-Path (Join-Path (Join-Path $root 'input') 'iso') 'a.iso') -Root $root | Should -Be 'input/iso/a.iso'
        $out = Join-Path (Join-Path ([System.IO.Path]::GetTempPath()) 'anderswo') 'b.iso'
        ConvertTo-ConfigPath -Path $out -Root $root | Should -Be ([System.IO.Path]::GetFullPath($out))
    }
    It 'Probe-Dateiliste: Windows-Medium ueber install.wim, Sprach-Medium ueber CABs' {
        $d = Join-Path ([System.IO.Path]::GetTempPath()) ('probe-' + [guid]::NewGuid().ToString('N'))
        try {
            $w = Join-Path $d 'win'; $l = Join-Path (Join-Path $d 'lp') 'LanguagesAndOptionalFeatures'
            New-Item -ItemType Directory -Path (Join-Path $w 'sources') -Force | Out-Null; New-Item -ItemType Directory -Path $l -Force | Out-Null
            Set-Content (Join-Path (Join-Path $w 'sources') 'install.wim') 'x'; Set-Content (Join-Path $w 'a.cab') 'x'
            Set-Content (Join-Path $l 'Microsoft-Windows-Client-Language-Pack_x64_de-de.cab') 'x'
            $pw = @(Get-IsoProbeFiles -MediaRoot $w)
            $pw | Should -Be @('sources\install.wim')
            Get-IsoKind -RelativeFiles $pw | Should -Be 'Windows'
            $pl = @(Get-IsoProbeFiles -MediaRoot (Join-Path $d 'lp'))
            $pl | Should -Be @('LanguagesAndOptionalFeatures\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab')
            Get-IsoKind -RelativeFiles $pl | Should -Be 'LanguagePack'
        }
        finally { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It 'Suchordner: Standard input\iso und input\langpack, nur vorhandene; eigene Ordner ersetzen den Standard' {
        $root = New-DetectRoot
        try {
            $c = Get-WinImagerDefaultConfig
            @(Get-IsoSearchFolders -Config $c -Root $root).Count | Should -Be 2
            Remove-Item -LiteralPath (Join-Path (Join-Path $root 'input') 'langpack') -Force
            @(Get-IsoSearchFolders -Config $c -Root $root).Count | Should -Be 1
            $extra = Join-Path $root 'meine-isos'; New-Item -ItemType Directory -Path $extra | Out-Null
            $c.source.autoDetectFolders = @($extra)
            $f = @(Get-IsoSearchFolders -Config $c -Root $root)
            $f | Should -Contain ([System.IO.Path]::GetFullPath($extra))
            $f | Should -Not -Contain (Join-Path (Join-Path $root 'input') 'langpack')
        }
        finally { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It 'Ende-zu-Ende (ohne Einhaengen): erkennt, uebernimmt nur gefundene Arten und aendert sonst nichts' {
        $root = New-DetectRoot
        try {
            $iso = Join-Path (Join-Path $root 'input') 'iso'; $lp = Join-Path (Join-Path $root 'input') 'langpack'
            foreach ($n in 'win-alt.iso', 'win-neu.iso', 'egal.iso') { Set-Content (Join-Path $iso $n) 'x' }
            Set-Content (Join-Path $lp 'sprachen.iso') 'x'; Set-Content (Join-Path $iso 'notiz.txt') 'x'
            $prov = {
                param($p, $e, $a)
                $n = Split-Path -Leaf $p
                $kind = if ($n -like 'win*') { 'Windows' } elseif ($n -like 'sprachen*') { 'LanguagePack' } else { 'Unknown' }
                $b = if ($n -eq 'win-alt.iso') { 26100 } else { 26200 }
                [pscustomobject]@{ Path = $p; Name = $n; Kind = $kind; Build = $b; LastWriteUtc = [datetime]'2026-01-01'; HasEdition = $true; Languages = @('de-DE', 'en-US'); Error = '' }
            }
            $c = Get-WinImagerDefaultConfig
            $r = Invoke-IsoAutoDetect -Config $c -Root $root -InfoProvider $prov
            @($r.Candidates).Count | Should -Be 4
            $r.Windows.Name | Should -Be 'win-neu.iso'
            ($r.Warnings -join ' ') | Should -Match 'egal.iso'
            $msg = @(Set-DetectedIsoPaths -Config $c -Result $r -Root $root)
            $c.source.isoPath | Should -Be 'input/iso/win-neu.iso'
            $c.languages.lpFodIsoPath | Should -Be 'input/langpack/sprachen.iso'
            $msg.Count | Should -Be 2
            # ohne Sprach-ISO bleibt der konfigurierte Pfad
            Remove-Item -LiteralPath (Join-Path $lp 'sprachen.iso')
            $c2 = Get-WinImagerDefaultConfig
            $r2 = Invoke-IsoAutoDetect -Config $c2 -Root $root -InfoProvider $prov
            @(Set-DetectedIsoPaths -Config $c2 -Result $r2 -Root $root).Count | Should -Be 1
            $c2.languages.lpFodIsoPath | Should -Be (Get-WinImagerDefaultConfig).languages.lpFodIsoPath
        }
        finally { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It 'Windows-ISO in anderer Sprache wird nicht gewaehlt (keine stille Ersetzung); unbekannte Sprache bleibt zulaessig' {
        $en = New-Cand 'en.iso' 'Windows' 26300; $en.Languages = @('en-US')
        $de = New-Cand 'de.iso' 'Windows' 26200; $de.Languages = @('de-DE')
        $r = Select-BestIso -Candidates @($en, $de) -BaseLanguage 'de-DE'
        $r.Windows.Name | Should -Be 'de.iso'
        ($r.Warnings -join ' ') | Should -Match 'en.iso'
        (Select-BestIso -Candidates @($en) -BaseLanguage 'de-DE').Windows | Should -BeNullOrEmpty
        (Select-BestIso -Candidates @($en, (New-Cand 'unbekannt.iso' 'Windows' 26200)) -BaseLanguage 'de-DE').Windows.Name | Should -Be 'unbekannt.iso'
        (Select-BestIso -Candidates @($en)).Windows.Name | Should -Be 'en.iso'   # ohne Basissprache keine Pruefung
    }
    It 'ADK-Werkzeuge: ohne ADK meldet die Initialisierung $false, mit gesetzten Werkzeugen $true' {
        try {
            Set-WinImagerTools $null
            $c = Get-WinImagerDefaultConfig; $c.paths.adkRoot = (Join-Path ([System.IO.Path]::GetTempPath()) ('kein-adk-' + [guid]::NewGuid().ToString('N')))
            Initialize-IsoDetectTools -Config $c | Should -BeFalse
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            Initialize-IsoDetectTools -Config $c | Should -BeTrue
        }
        finally { Set-WinImagerTools $null }
    }
    It 'unlesbare ISO bricht die Erkennung nicht ab, sondern wird gemeldet' {
        $root = New-DetectRoot
        try {
            Set-Content (Join-Path (Join-Path (Join-Path $root 'input') 'iso') 'kaputt.iso') 'x'
            $r = Invoke-IsoAutoDetect -Config (Get-WinImagerDefaultConfig) -Root $root -InfoProvider { param($p, $e, $a) throw 'Mount fehlgeschlagen' }
            $r.Windows | Should -BeNullOrEmpty
            ($r.Warnings -join ' ') | Should -Match 'kaputt.iso'
        }
        finally { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Describe 'Domaenen-Join (Unattend)' {
    BeforeAll {
        $script:Tpl2 = Get-Content (Join-Path $script:Root 'src\templates\unattend.template.xml') -Raw
        function New-JoinRuntime {
            param([bool]$Enabled = $true)
            $c = Get-WinImagerDefaultConfig; $c.phase2.enabled = $Enabled; $c.phase2.mode = 'domain'
            $c.phase2.domain.name = 'corp.example.com'; $c.phase2.domain.ou = 'OU=Clients,DC=corp,DC=example,DC=com'
            ConvertFrom-Json (New-RuntimeConfig -Config $c | ConvertTo-Json -Depth 8)
        }
        function Get-Ns { param($Doc) $ns = New-Object System.Xml.XmlNamespaceManager($Doc.NameTable); $ns.AddNamespace('u', 'urn:schemas-microsoft-com:unattend'); $ns }
    }
    It 'Konto-Eingabe: user, DOMAIN\user, user@domain, leer' {
        $a = ConvertTo-JoinAccount -InputText 'svc-join' -DefaultDomain 'corp.example.com'
        $a.Username | Should -Be 'svc-join'; $a.Domain | Should -Be 'corp.example.com'
        $b = ConvertTo-JoinAccount -InputText 'CORP\svc-join' -DefaultDomain 'corp.example.com'
        $b.Username | Should -Be 'svc-join'; $b.Domain | Should -Be 'CORP'
        $c = ConvertTo-JoinAccount -InputText 'svc-join@other.example.com' -DefaultDomain 'corp.example.com'
        $c.Username | Should -Be 'svc-join'; $c.Domain | Should -Be 'other.example.com'
        ConvertTo-JoinAccount -InputText '  ' -DefaultDomain 'x.example.com' | Should -BeNullOrEmpty
        ConvertTo-JoinAccount -InputText 'CORP\' -DefaultDomain 'x.example.com' | Should -BeNullOrEmpty
        ConvertTo-JoinAccount -InputText '@corp' -DefaultDomain 'x.example.com' | Should -BeNullOrEmpty
    }
    It 'Computername: Praefix + Seriennummer, max. 15 Zeichen, keine Platzhalter-Seriennummern' {
        Get-ComputerNameFromSerial -Serial '5CG1234XYZ' -Prefix 'LT-' | Should -Be 'LT-5CG1234XYZ'
        Get-ComputerNameFromSerial -Serial 'abc 123' | Should -Be 'ABC123'
        Get-ComputerNameFromSerial -Serial 'ABCDEFGHIJKLMNOPQRST' -Prefix 'PC-' | Should -Be 'PC-IJKLMNOPQRST'
        (Get-ComputerNameFromSerial -Serial 'ABCDEFGHIJKLMNOPQRST').Length | Should -Be 15
        foreach ($bad in '', 'To Be Filled By O.E.M.', 'Default string', 'None', '00000000', '1234567') { Get-ComputerNameFromSerial -Serial $bad | Should -BeNullOrEmpty -Because "Eingabe '$bad'" }
        Get-ComputerNameFromSerial -Serial 'ABC' -Prefix 'ABCDEFGHIJKLMNO' | Should -BeNullOrEmpty
    }
    It 'Join-Block: gueltiges XML, Sonderzeichen werden escaped und kommen unveraendert zurueck' {
        $rt = New-JoinRuntime
        $v = Get-UnattendValues -Runtime $rt -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz' -ComputerName 'LT-ABC1234' -JoinDomain 'CORP' -JoinUser 'svc<join>' -JoinPlainPassword 'P&ss"w<o>rd'
        $xml = Resolve-UnattendTemplate -Template $script:Tpl2 -Values $v
        $doc = [xml]$xml; $ns = Get-Ns $doc
        $doc.SelectSingleNode('//u:settings[@pass="specialize"]/u:component[@name="Microsoft-Windows-UnattendedJoin"]', $ns) | Should -Not -BeNullOrEmpty
        $doc.SelectSingleNode('//u:Identification/u:JoinDomain', $ns).InnerText | Should -Be 'corp.example.com'
        $doc.SelectSingleNode('//u:Identification/u:MachineObjectOU', $ns).InnerText | Should -Be 'OU=Clients,DC=corp,DC=example,DC=com'
        $doc.SelectSingleNode('//u:Credentials/u:Domain', $ns).InnerText | Should -Be 'CORP'
        $doc.SelectSingleNode('//u:Credentials/u:Username', $ns).InnerText | Should -Be 'svc<join>'
        $doc.SelectSingleNode('//u:Credentials/u:Password', $ns).InnerText | Should -Be 'P&ss"w<o>rd'
        $doc.SelectSingleNode('//u:settings[@pass="specialize"]/u:component[@name="Microsoft-Windows-Shell-Setup"]/u:ComputerName', $ns).InnerText | Should -Be 'LT-ABC1234'
        $doc.SelectSingleNode('//u:AutoLogon/u:Domain', $ns).InnerText | Should -Be '.'
    }
    It 'ohne OU kein MachineObjectOU-Element' {
        $rt = New-JoinRuntime; $rt.domainJoin.ou = ''
        $v = Get-UnattendValues -Runtime $rt -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz' -JoinUser 'svc' -JoinPlainPassword 'Geheim1!'
        (Resolve-UnattendTemplate -Template $script:Tpl2 -Values $v) | Should -Not -Match 'MachineObjectOU'
    }
    It 'kein Join ohne Aktivierung oder ohne Konto/Kennwort' {
        $off = New-JoinRuntime -Enabled $false
        $v = Get-UnattendValues -Runtime $off -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz' -JoinUser 'svc' -JoinPlainPassword 'Geheim1!'
        (Resolve-UnattendTemplate -Template $script:Tpl2 -Values $v) | Should -Not -Match 'UnattendedJoin'
        $on = New-JoinRuntime
        foreach ($case in @{ U = ''; P = 'x' }, @{ U = 'svc'; P = '' }) {
            $v2 = Get-UnattendValues -Runtime $on -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz' -JoinUser $case.U -JoinPlainPassword $case.P
            $x = Resolve-UnattendTemplate -Template $script:Tpl2 -Values $v2
            $x | Should -Not -Match 'UnattendedJoin'
            $x | Should -Not -Match '<Domain>'
        }
    }
    It 'Computername-Block lehnt ungueltige Namen ab' {
        { New-UnattendComputerNameBlock -Name 'zu-lang-zu-lang-zu' } | Should -Throw
        { New-UnattendComputerNameBlock -Name 'a<b' } | Should -Throw
        New-UnattendComputerNameBlock -Name '' | Should -Be ''
    }
}

Describe 'Eigenstaendigkeit der WinPE-Bibliotheken' {
    It 'Unattend.ps1 und WinPE.ps1 haengen von keiner anderen lib-Datei ab' {
        foreach ($f in 'Unattend.ps1', 'WinPE.ps1') {
            $text = Get-Content (Join-Path $script:Root "src\lib\$f") -Raw
            $text | Should -Not -Match 'Write-WinImagerLog|Invoke-Native|Invoke-Dism|Resolve-WinImagerPath|Get-WinImagerRoot'
        }
    }
}

Describe 'Aufraeum-Entscheidung des temporaeren Kontos' {
    BeforeAll { . (Join-Path $script:Root 'src\payload\Cleanup-TempAccount.ps1') -AccountName 'WinImagerSetup' }
    It 'raeumt nicht auf, solange nicht beigetreten' { (Get-CleanupDecision -Joined $false -OtherEnabledAdmins 3 -Force $false).Proceed | Should -BeFalse }
    It 'raeumt nicht auf ohne anderen Administrator (Aussperrschutz)' { (Get-CleanupDecision -Joined $true -OtherEnabledAdmins 0 -Force $false).Proceed | Should -BeFalse }
    It 'raeumt auf nach Join mit anderem Administrator' { (Get-CleanupDecision -Joined $true -OtherEnabledAdmins 1 -Force $false).Proceed | Should -BeTrue }
    It 'Force umgeht die Bedingungen (manuell durch Techniker)' { (Get-CleanupDecision -Joined $false -OtherEnabledAdmins 0 -Force $true).Proceed | Should -BeTrue }
}

Describe 'GUI-Modell' {
    It 'jeder Feldpfad existiert in der Default-Konfiguration' {
        $cfg = Get-WinImagerDefaultConfig
        foreach ($p in Get-GuiPages) {
            foreach ($f in $p.Fields) {
                $cur = $cfg
                foreach ($seg in $f.Path.Split('.')) { $cur.Contains($seg) | Should -BeTrue -Because $f.Path; $cur = $cur[$seg] }
            }
        }
    }
    It 'GUI-Text-Konvertierung (Zeilen, Zahlen, Bool)' {
        $lines = ConvertFrom-GuiText -Type 'lines' -Value "en-US`r`nfr-FR`r`n`r`n"
        $lines | Should -Be @('en-US', 'fr-FR')
        ConvertFrom-GuiText -Type 'int' -Value ' 12 ' | Should -Be 12
        ConvertTo-GuiText -Type 'lines' -Value @('a', 'b') | Should -Be "a`r`nb"
    }
    It 'Set-ByPath/Get-ByPath und Grid-Roundtrip' {
        $c = [ordered]@{}
        Set-ByPath -Object $c -Path 'a.b.c' -Value 5
        Get-ByPath -Object $c -Path 'a.b.c' | Should -Be 5
        $rows = ConvertTo-GridRows -Grid 'drivers' -Items @([ordered]@{ id = 'M'; match = @('A', 'B'); path = 'M' })
        $back = ConvertFrom-GridRows -Grid 'drivers' -Rows $rows
        $back[0].id | Should -Be 'M'; @($back[0].match).Count | Should -Be 2
    }
}

Describe 'Abnahme-Korrekturen: DISM-Pfade mit echtem Parameter-Binding' {
    # Invoke-Native wird gemockt (nicht Invoke-Dism), damit die [int[]]-Bindung von Invoke-Dism/Add-WinImagerPackage wirklich laeuft.
    BeforeAll {
        InModuleScope WinImager { Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' }) }
    }
    It 'Add-WinImagerPackage -TolerateNotApplicable laeuft ohne Ueberlauf (Regression B1)' {
        InModuleScope WinImager {
            Mock Invoke-Native { [pscustomobject]@{ ExitCode = -2146498530; Output = @() } }
            { Add-WinImagerPackage -MountDir 'C:\m' -PackagePath 'C:\u\a.msu' -TolerateNotApplicable } | Should -Not -Throw
        }
    }
    It 'Add-WinImagerPackage ohne Toleranz uebergibt nur 0/3010 als erlaubt' {
        InModuleScope WinImager {
            $script:seen = $null
            Mock Invoke-Native { $script:seen = $AllowedExitCodes; [pscustomobject]@{ ExitCode = 0; Output = @() } }
            Add-WinImagerPackage -MountDir 'C:\m' -PackagePath 'C:\u\a.msu' | Out-Null
            $script:seen | Should -Be @(0, 3010)
        }
    }
    It 'Install-WinImagerUpdates: LCU wirksam -> gibt neue Version zurueck' {
        InModuleScope WinImager {
            $script:n = 0
            Mock Invoke-Native {
                if (($Arguments -join ' ') -match '/Get-Packages') {
                    $script:n++
                    $v = if ($script:n -eq 1) { '26200.6584.1.5' } else { '26200.9711.1.9' }
                    [pscustomobject]@{ ExitCode = 0; Output = @("Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~$v", 'State : Installed') }
                }
                else { [pscustomobject]@{ ExitCode = 0; Output = @() } }
            }
            $items = @([pscustomobject]@{ Path = 'C:\u\windows11.0-kb5127648-x64.msu'; Kind = 'LCU'; ExpectedVersion = '26200.9711' })
            (Install-WinImagerUpdates -MountDir 'C:\m' -Items $items) | Should -Be ([version]'26200.9711.1.9')
        }
    }
    It 'Install-WinImagerUpdates: nicht anwendbares LCU (Version unveraendert) bricht ab (Regression H2)' {
        InModuleScope WinImager {
            Mock Invoke-Native {
                if (($Arguments -join ' ') -match '/Get-Packages') { [pscustomobject]@{ ExitCode = 0; Output = @('Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26200.6584.1.5', 'State : Installed') } }
                else { [pscustomobject]@{ ExitCode = -2146498530; Output = @() } }
            }
            $items = @([pscustomobject]@{ Path = 'C:\u\windows11.0-kb5127648-x64.msu'; Kind = 'LCU'; ExpectedVersion = '26200.9711' })
            { Install-WinImagerUpdates -MountDir 'C:\m' -Items $items } | Should -Throw '*nicht wirksam*'
        }
    }
    It 'Test-LcuEffective' {
        Test-LcuEffective -Before ([version]'26200.6584.1.5') -After ([version]'26200.9711.1.9') -Expected ([version]'26200.9711') | Should -BeTrue
        Test-LcuEffective -Before ([version]'26200.6584.1.5') -After ([version]'26200.6584.1.5') -Expected ([version]'26200.9711') | Should -BeFalse
        Test-LcuEffective -Before ([version]'26200.6584.1.5') -After ([version]'26200.6584.1.5') -Expected $null | Should -BeFalse
        Test-LcuEffective -Before $null -After $null -Expected $null | Should -BeFalse
    }
    It 'Get-WimImageDetail liest Build aus der Detailabfrage (Regression H1)' {
        InModuleScope WinImager {
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            Mock Invoke-Native {
                [pscustomobject]@{ ExitCode = 0; Output = @('Deployment Image Servicing and Management tool', 'Version: 10.0.26100.1', '', 'Details for image : D:\sources\install.wim', '',
                        'Index : 5', 'Name : Windows 11 Pro', 'Description : Windows 11 Pro', 'Size : 20,123,456,789 bytes', 'WIM Bootable : No', 'Architecture : x64',
                        'Version : 10.0.26200', 'ServicePack Build : 6584', 'Edition : Professional', 'Languages :', '        de-DE (Default)') }
            }
            $d = Get-WimImageDetail -WimPath 'D:\sources\install.wim' -Index 5
            $d.Build | Should -Be 26200
            $d.Edition | Should -Be 'Professional'
        }
    }
    It 'Get-WimImageDetail bricht ab, wenn keine Version geliefert wird' {
        InModuleScope WinImager {
            Mock Invoke-Native { [pscustomobject]@{ ExitCode = 0; Output = @('Index : 5', 'Name : Windows 11 Pro', 'Size : 1 bytes') } }
            { Get-WimImageDetail -WimPath 'x.wim' -Index 5 } | Should -Throw '*nicht ermittelbar*'
        }
    }
}

Describe 'Abnahme-Korrekturen: Sicherheit und Robustheit' {
    It 'Sicherheitsabfrage ist nicht abschaltbar: confirmWipe wird abgelehnt' {
        $c = Get-WinImagerDefaultConfig; $c.safety['confirmWipe'] = $false
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'confirmWipe'
    }
    It 'Wrapper: Bestaetigung steht vor dem Start von Setup und es gibt keinen Schalter dafuer' {
        $t = Get-Content (Join-Path $script:Root 'src\winpe\Start-WinImagerSetup.ps1') -Raw
        $t | Should -Not -Match 'confirmWipe'
        $t.IndexOf('Test-ConfirmationInput') | Should -BeLessThan $t.IndexOf('Start-Process -FilePath $setup')
        $t.IndexOf('Test-MediaDiskKnown') | Should -BeLessThan $t.IndexOf('Select-TargetDisk')
    }
    It 'Medienplatte unbekannt und nicht optisch -> fail-closed' {
        Test-MediaDiskKnown -MediaDisks @() -IsOptical $false | Should -BeFalse
        Test-MediaDiskKnown -MediaDisks @() -IsOptical $true | Should -BeTrue
        Test-MediaDiskKnown -MediaDisks @(0) -IsOptical $false | Should -BeTrue
    }
    It 'CAB-Version aus update.mum' {
        ConvertFrom-MumVersion -MumText '<assembly><assemblyIdentity name="Microsoft-Windows-Client-LanguagePack-Package" version="10.0.26200.1" language="de-DE"/></assembly>' | Should -Be ([version]'10.0.26200.1')
    }
    It 'Log-Schwaerzung laesst SHA-256-Hashes lesbar, maskiert aber Base64' {
        $h = ('ab12' * 16)
        (Protect-LogText "ISO SHA-256: $h") | Should -Match $h
        (Protect-LogText ('Blob ' + ('QUJD' * 20))) | Should -Not -Match 'QUJDQUJD'
    }
    It 'GUI: leere Zeilenliste ergibt leeres Array, nicht $null' {
        $v = ConvertFrom-GuiText -Type 'lines' -Value ''
        $null -ne $v | Should -BeTrue
        @($v).Count | Should -Be 0
    }
    It 'Unattend: offlineServicing nur mit Treiberpfad' {
        $tpl = Get-Content (Join-Path $script:Root 'src\templates\unattend.template.xml') -Raw
        $rt = ConvertFrom-Json ((New-RuntimeConfig -Config (Get-WinImagerDefaultConfig)) | ConvertTo-Json -Depth 8)
        $without = Resolve-UnattendTemplate -Template $tpl -Values (Get-UnattendValues -Runtime $rt -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz')
        $without | Should -Not -Match 'offlineServicing'
        $with = Resolve-UnattendTemplate -Template $tpl -Values (Get-UnattendValues -Runtime $rt -DiskNumber 0 -DiskSizeMb 300000 -PlainPassword 'Abc123!xYz' -DriverPath 'E:\WinImager\Drivers\X')
        $with | Should -Match 'offlineServicing'
    }
    It '.cmd-Dateien haben CRLF' {
        foreach ($f in 'Start-Gui.cmd', 'Start-Gui-Diagnose.cmd', 'src\winpe\Start-WinImager.cmd', 'src\payload\SetupComplete.cmd') {
            (Get-Content (Join-Path $script:Root $f) -Raw) | Should -Match "`r`n"
        }
    }
}

Describe 'Programme (Software-Liste statt Agent)' {
    It 'Defaults enthalten Agent als ersten, gueltigen Eintrag' {
        $c = Get-WinImagerDefaultConfig
        $c.software.items[0].name | Should -Be 'Beispiel-Agent'
        $c.software.items[0].detectService | Should -Be 'Beispiel-Agent'
        @(Test-WinImagerConfig -Config $c) | Should -BeNullOrEmpty
    }
    It 'Migration: alter agent-Abschnitt (schemaVersion 1) wird zu software.items' {
        $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('old-' + [guid]::NewGuid() + '.json')
        '{ "schemaVersion": 1, "agent": { "enabled": true, "installer": "x/SetupClient.exe", "configFile": "x/agent-init.dat", "installArgs": "/S /Q", "deleteStagingAfterInstall": false } }' | Set-Content $tmp
        $c = Read-WinImagerConfig -Path $tmp; Remove-Item $tmp
        $c.schemaVersion | Should -Be 2
        $c.Contains('agent') | Should -BeFalse
        $c.software.items[0].installer | Should -Be 'x/SetupClient.exe'
        $c.software.items[0].args | Should -Be '/S /Q'
        @($c.software.items[0].files) | Should -Be @('x/agent-init.dat')
        $c.software.items[0].deleteStagingAfterInstall | Should -BeFalse
        @(Test-WinImagerConfig -Config $c) | Should -BeNullOrEmpty
    }
    It 'weitere Programme: Validierung (Typ/Endung, doppelte Namen, Pflichtfelder)' {
        $c = Get-WinImagerDefaultConfig
        $c.software.items = @(
            [ordered]@{ name = 'A'; enabled = $true; installer = 'a.msi'; files = @(); args = ''; type = 'exe'; successCodes = @(0); detectService = ''; timeoutMin = 15; deleteStagingAfterInstall = $true },
            [ordered]@{ name = 'a'; enabled = $true; installer = 'b.exe'; files = @(); args = ''; type = 'exe'; successCodes = @(0); detectService = ''; timeoutMin = 15; deleteStagingAfterInstall = $true },
            [ordered]@{ name = 'C'; enabled = $true; installer = ''; files = @(); args = ''; type = 'exe'; successCodes = @(0); detectService = ''; timeoutMin = 999; deleteStagingAfterInstall = $true })
        $e = (@(Test-WinImagerConfig -Config $c) -join ' | ')
        $e | Should -Match 'passt nicht zur Dateiendung'
        $e | Should -Match 'doppelt'
        $e | Should -Match 'installer fehlt'
    }
    It 'Payload: nur aktive Eintraege, stabile Reihenfolge und Ordnernamen' {
        $items = @(
            [ordered]@{ name = 'Beispiel-Agent'; enabled = $true; installer = 'a\SetupClient.exe'; files = @('a\init.dat'); args = '/S'; type = 'exe'; successCodes = @(); detectService = 'Beispiel-Agent'; timeoutMin = 15; deleteStagingAfterInstall = $true },
            [ordered]@{ name = 'Aus'; enabled = $false; installer = 'x.exe'; files = @(); args = ''; type = 'exe'; successCodes = @(0); detectService = ''; timeoutMin = 15; deleteStagingAfterInstall = $true },
            [ordered]@{ name = '7-Zip'; enabled = $true; installer = 'b/7z.msi'; files = @(); args = ''; type = 'msi'; successCodes = @(0); detectService = ''; timeoutMin = 10; deleteStagingAfterInstall = $true })
        $p = New-SoftwarePayload -Items $items
        @($p).Count | Should -Be 2
        $p[0].folder | Should -Be '01_Agent_Client'
        $p[1].folder | Should -Be '02_7-Zip'
        @($p[0].successCodes) | Should -Be @(0, 3010, 1641)   # Standard, wenn leer
        $p[0].installer | Should -Be 'SetupClient.exe'
    }
    It 'Installationsaufruf je Typ (mit Quoting) und Exitcode-Pruefung' {
        if (-not $env:ProgramData) { $env:ProgramData = [System.IO.Path]::GetTempPath() }   # unter Linux nicht gesetzt
        . (Join-Path $script:Root 'src/payload/Invoke-WinImagerPostSetup.ps1')
        (Get-InstallCommand -Type 'exe' -InstallerPath 'C:\a b\x.exe' -Arguments '/S').FilePath | Should -Be 'C:\a b\x.exe'
        (Get-InstallCommand -Type 'msi' -InstallerPath 'C:\a b\x.msi' -Arguments 'ALLUSERS=1').Arguments | Should -Be '/i "C:\a b\x.msi" /qn /norestart ALLUSERS=1'
        (Get-InstallCommand -Type 'ps1' -InstallerPath 'C:\x.ps1').Arguments | Should -Be '-NoProfile -ExecutionPolicy Bypass -File "C:\x.ps1"'
        (Get-InstallCommand -Type 'cmd' -InstallerPath 'C:\x.cmd' -Arguments 'a').Arguments | Should -Be '/c ""C:\x.cmd" a"'
        { Get-InstallCommand -Type 'zip' -InstallerPath 'x' } | Should -Throw
        Test-InstallSuccess -ExitCode 3010 -SuccessCodes @() | Should -BeTrue
        Test-InstallSuccess -ExitCode 1603 -SuccessCodes @(0) | Should -BeFalse
    }
    It 'Agent-/Programm-Dateien: Prereq und Log nennen nur Namen (keine Inhalte)' {
        $t = Get-Content (Join-Path $script:Root 'src\lib\Payload.ps1') -Raw
        $t | Should -Not -Match 'Get-Content[^\r\n]*\$(src|inst|f)\b'   # Installer/Konfig werden nie gelesen
    }
}

Describe 'Windows-Apps, Features, Capabilities' {
    BeforeAll {
        $script:AppxOut = @('Deployment Image Servicing and Management tool', 'Version: 10.0.26100.1', '', 'Image Version: 10.0.26200.1', '', 'Packages listing:', '',
            'DisplayName : Microsoft.BingNews', 'Version : 4.55.62231.0', 'Architecture : neutral', 'ResourceId : ~', 'PackageName : Microsoft.BingNews_4.55.62231.0_neutral_~_8wekyb3d8bbwe', 'Regions : None', '',
            'DisplayName : Microsoft.WindowsStore', 'Version : 22407.1.0.0', 'PackageName : Microsoft.WindowsStore_22407.1.0.0_neutral_~_8wekyb3d8bbwe', '',
            'DisplayName : Microsoft.HEIFImageExtension', 'PackageName : Microsoft.HEIFImageExtension_1.0.0.0_x64__8wekyb3d8bbwe', '',
            'DisplayName : Clipchamp.Clipchamp', 'PackageName : Clipchamp.Clipchamp_3.0.0.0_neutral__yxz26nhyzhsrt')
    }
    It 'parst Get-ProvisionedAppxPackages' {
        $a = ConvertFrom-DismAppx -Lines $script:AppxOut
        $a.Count | Should -Be 4
        $a[0].DisplayName | Should -Be 'Microsoft.BingNews'
        $a[0].PackageName | Should -Match '^Microsoft.BingNews_4'
    }
    It 'Auswahl: exakt/Wildcard, Schutz gewinnt immer, Muster ohne Treffer werden gemeldet' {
        $a = ConvertFrom-DismAppx -Lines $script:AppxOut
        $r = Select-AppsToRemove -Installed $a -Patterns @('Microsoft.BingNews', 'Clipchamp.*', 'Microsoft.WindowsStore', 'Microsoft.*Extension*', 'Gibt.Es.Nicht')
        @($r.Remove | ForEach-Object DisplayName) | Should -Be @('Microsoft.BingNews', 'Clipchamp.Clipchamp')
        @($r.Skipped | ForEach-Object { $_.App.DisplayName }) | Should -Contain 'Microsoft.WindowsStore'
        @($r.Skipped | ForEach-Object { $_.App.DisplayName }) | Should -Contain 'Microsoft.HEIFImageExtension'
        $r.Unmatched | Should -Be @('Gibt.Es.Nicht')
    }
    It 'kein Praefix-Matching ohne Platzhalter' {
        Test-NamePatternMatch -Name 'Microsoft.BingNewsX' -Pattern 'Microsoft.BingNews' | Should -BeFalse
        Test-NamePatternMatch -Name 'microsoft.bingnews' -Pattern 'Microsoft.BingNews' | Should -BeTrue
    }
    It 'kein Kandidat und keine "Typische Auswahl" enthaelt ein geschuetztes Paket' {
        foreach ($p in @(Get-AppCandidates | ForEach-Object Pattern) + @(Get-RecommendedAppPatterns)) { Test-AppProtected -DisplayName $p | Should -BeFalse -Because $p }
    }
    It 'Auswahl und Checkliste (Split/Join)' {
        $cur = @(Get-AppCandidates | ForEach-Object Pattern)
        $s = Split-AppSelection -Remove @('Microsoft.BingNews', 'Eigene.App') -Curated $cur
        $s.Checked | Should -Be @('Microsoft.BingNews'); $s.Extra | Should -Be @('Eigene.App')
        Join-AppSelection -Checked $s.Checked -Extra $s.Extra | Should -Be @('Microsoft.BingNews', 'Eigene.App')
    }
    It 'parst Features und Capabilities' {
        $f = ConvertFrom-DismFeatures -Lines @('Feature Name : NetFx3', 'State : Disabled', '', 'Feature Name : SMB1Protocol', 'State : Enabled')
        $f.Count | Should -Be 2; $f[1].State | Should -Be 'Enabled'
        $c = ConvertFrom-DismCapabilities -Lines @('Capability Identity : Microsoft.Windows.Notepad.System~~~~0.0.1.0', 'State : Installed', '', 'Capability Identity : OpenSSH.Client~~~~0.0.1.0', 'State : Not Present')
        $c[0].Name | Should -Be 'Microsoft.Windows.Notepad.System'
        @(Select-CapabilityMatches -Capabilities $c -Patterns @('Microsoft.Windows.Notepad.System') -States @('Installed')).Count | Should -Be 1
        @(Select-CapabilityMatches -Capabilities $c -Patterns @('OpenSSH.*') -States @('Installed')).Count | Should -Be 0
    }
    It 'Konfigpruefung: gleiches Feature in enable und disable' {
        $c = Get-WinImagerDefaultConfig; $c.features.enable = @('NetFx3'); $c.features.disable = @('NetFx3')
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'enable und disable'
    }
    It 'Set-WinImagerFeatures: unbekannte Namen brechen ab; Reihenfolge disable -> enable; NetFx3 mit Quelle' {
        InModuleScope WinImager {
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            $script:calls = @()
            Mock Invoke-Native {
                $line = $Arguments -join ' '
                if ($line -match '/Get-Features') { [pscustomobject]@{ ExitCode = 0; Output = @('Feature Name : NetFx3', 'State : Disabled', '', 'Feature Name : SMB1Protocol', 'State : Enabled') } }
                else { $script:calls += $line; [pscustomobject]@{ ExitCode = 0; Output = @() } }
            }
            $src = [System.IO.Path]::GetTempPath()
            { Set-WinImagerFeatures -MountDir 'C:\m' -Enable @('Gibts.Nicht') } | Should -Throw '*Unbekannte Features*'
            $script:calls = @()
            Set-WinImagerFeatures -MountDir 'C:\m' -Enable @('NetFx3') -Disable @('SMB1Protocol') -Source $src
            $script:calls[0] | Should -Match '/Disable-Feature /FeatureName:SMB1Protocol'
            $script:calls[1] | Should -Match '/Enable-Feature /FeatureName:NetFx3 /All /Source:.*/LimitAccess'
        }
    }
    It 'Remove-WinImagerApps entfernt nur passende, ungeschuetzte Pakete' {
        InModuleScope WinImager {
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            $script:removed = @()
            Mock Invoke-Native {
                $line = $Arguments -join ' '
                if ($line -match '/Get-ProvisionedAppxPackages') { [pscustomobject]@{ ExitCode = 0; Output = @('DisplayName : Microsoft.BingNews', 'PackageName : Microsoft.BingNews_1_neutral_~_x', 'DisplayName : Microsoft.WindowsStore', 'PackageName : Microsoft.WindowsStore_1_neutral_~_x') } }
                else { $script:removed += $line; [pscustomobject]@{ ExitCode = 0; Output = @() } }
            }
            (Remove-WinImagerApps -MountDir 'C:\m' -Patterns @('Microsoft.BingNews', 'Microsoft.WindowsStore')) | Should -Be 1
            @($script:removed).Count | Should -Be 1
            $script:removed[0] | Should -Match '/Remove-ProvisionedAppxPackage /PackageName:Microsoft.BingNews_1_neutral_~_x'
        }
    }
}

Describe 'Abnahme Runde 2: Wirksamkeit, Robustheit, Verhalten' {
    It 'Cleanup: Mitglieder aus "net localgroup" (englisch und deutsch)' {
        . (Join-Path $script:Root 'src\payload\Cleanup-TempAccount.ps1') -AccountName 'WinImagerSetup'
        $en = @('Alias name     Administrators', 'Comment        x', '', 'Members', '', '-------------------------------------------------------------------------------', 'Administrator', 'AzureAD\Max Muster', 'CONTOSO\Domain Admins', 'The command completed successfully.')
        $de = @('Aliasname     Administratoren', '', 'Mitglieder', '', '-------------------------------------------------------------------------------', 'Administrator', 'WinImagerSetup', 'Der Befehl wurde erfolgreich ausgefuehrt.')
        ConvertFrom-NetLocalGroup -Lines $en | Should -Be @('Administrator', 'AzureAD\Max Muster', 'CONTOSO\Domain Admins')
        ConvertFrom-NetLocalGroup -Lines $de | Should -Be @('Administrator', 'WinImagerSetup')
        @(ConvertFrom-NetLocalGroup -Lines @('kein Format')).Count | Should -Be 0
    }
    It 'requireLcu ist standardmaessig an; Build bricht ohne LCU ab (Skript prueft requireLcu)' {
        (Get-WinImagerDefaultConfig).updates.requireLcu | Should -BeTrue
        (Get-Content (Join-Path $script:Root 'Build-WinImagerIso.ps1') -Raw) | Should -Match 'requireLcu'
    }
    It 'Hyper-V-Test: leeres cumulativeUpdate im Manifest ist ein FAIL' {
        (Get-Content (Join-Path $script:Root 'tests\Test-HyperV.ps1') -Raw) | Should -Match "Manifest weist ein kumulatives Update"
    }
    It 'Hyper-V-Testpasswort enthaelt kein y/z (deutsche Tastatur in WinPE)' {
        $t = Get-Content (Join-Path $script:Root 'tests\Test-HyperV.ps1') -Raw
        $m = [regex]::Match($t, "function New-TestPassword \{ \`$c = '([^']+)'")
        $m.Success | Should -BeTrue
        $m.Groups[1].Value | Should -Not -Match '[yzYZ]'
    }
    It 'allowBuildMismatch ist standardmaessig aus' { (Get-WinImagerDefaultConfig).prerequisites.allowBuildMismatch | Should -BeFalse }
    It 'Quoting: Pfad mit Leerzeichen und End-Backslash' {
        Format-NativeArg 'C:\a b\' | Should -Be '"C:\a b\\"'
    }
    It 'Erlaubter Exitcode ist exakt 0x800F081E (Int32)' {
        (-2146498530) | Should -Be 0x800F081E
    }
    It 'Katalog-Host-Pruefung: Microsoft erlaubt, fremder Host bricht ab' {
        InModuleScope WinImager {
            Mock Invoke-WebRequest { [pscustomobject]@{ Content = "downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/a.msu';" } }
            @(Get-CatalogDownloadUrls -UpdateId 'x').Count | Should -Be 1
            Mock Invoke-WebRequest { [pscustomobject]@{ Content = "downloadInformation[0].files[0].url = 'https://evil.example.com/a.msu';" } }
            { Get-CatalogDownloadUrls -UpdateId 'x' } | Should -Throw '*Download-Host*'
        }
    }
    It 'Sprachreihenfolge: Basis-LP, Basis-FoD, dann Zusatzsprache; danach Set-AllIntl' {
        InModuleScope WinImager {
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            $d = Join-Path ([System.IO.Path]::GetTempPath()) ('lp2-' + [guid]::NewGuid()); New-Item -ItemType Directory $d | Out-Null
            foreach ($n in 'Microsoft-Windows-Client-Language-Pack_x64_de-de.cab', 'Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~.cab', 'Microsoft-Windows-Client-Language-Pack_x64_en-us.cab') { New-Item -ItemType File (Join-Path $d $n) | Out-Null }
            $script:order = @()
            Mock Invoke-Native {
                $line = $Arguments -join ' '
                if ($line -match '/Get-Intl') { [pscustomobject]@{ ExitCode = 0; Output = @('Default system UI language : de-DE') } }
                else { $script:order += $line; [pscustomobject]@{ ExitCode = 0; Output = @() } }
            }
            $lang = [ordered]@{ base = 'de-DE'; additional = @('en-US'); fods = @('Basic'); inputLocale = '0407:00000407'; timeZone = 'W. Europe Standard Time' }
            Install-WinImagerLanguages -MountDir 'C:\m' -LpRoot $d -LanguageConfig $lang
            Remove-Item $d -Recurse -Force
            $adds = @($script:order | Where-Object { $_ -match '/Add-Package' })
            $adds.Count | Should -Be 3
            $adds[0] | Should -Match 'Client-Language-Pack_x64_de-de'
            $adds[1] | Should -Match 'LanguageFeatures-Basic-de-de'
            $adds[2] | Should -Match 'Client-Language-Pack_x64_en-us'
            ($script:order | Select-Object -Last 3)[0] | Should -Match '/Set-AllIntl:de-DE'
        }
    }
    It 'CheckOnly-Konfig: Inventarskript und GUI-Seiten existieren' {
        Test-Path (Join-Path $script:Root 'Export-ImageInventory.ps1') | Should -BeTrue
        @(Get-GuiPages | ForEach-Object Id) | Should -Contain 'software'
        @(Get-GuiPages | ForEach-Object Id) | Should -Contain 'apps'
        @(Get-GuiPages | ForEach-Object Id) | Should -Contain 'features'
        @(Get-GuiPages | ForEach-Object Id) | Should -Not -Contain 'agent'
    }
}

Describe 'Wrapper-Verhalten (Skript laeuft mit gemockten Windows-Cmdlets)' {
    BeforeAll {
        # Stubs, damit Pester die unter Linux fehlenden Cmdlets mocken kann
        function Get-Disk { } ; function Get-Volume { } ; function Get-Partition { } ; function Get-CimInstance { } ; function Clear-Host { }
        $script:Wrapper = Join-Path $script:Root 'src\winpe\Start-WinImagerSetup.ps1'
        function New-WrapperRoot {
            param([string]$Mode = 'type-word')
            $r = Join-Path ([System.IO.Path]::GetTempPath()) ('wrap-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory (Join-Path $r 'lib') | Out-Null
            foreach ($f in 'Unattend.ps1', 'WinPE.ps1') { Copy-Item (Join-Path $script:Root "src\lib\$f") (Join-Path $r 'lib') }
            Copy-Item (Join-Path $script:Root 'src\templates\unattend.template.xml') $r
            $rt = New-RuntimeConfig -Config (Get-WinImagerDefaultConfig)
            $rt.safety.confirmationMode = $Mode; $rt.drivers.onNoMatch = 'continue'
            $rt | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $r 'runtime.json')
            $m = Join-Path $r 'media'; New-Item -ItemType Directory $m | Out-Null
            @{ Root = $r; Media = $m }
        }
        function New-Disk { param($n, $bus, $gb, $serial = 'SER12345') [pscustomobject]@{ Number = $n; BusType = $bus; Size = [int64]$gb * 1GB; FriendlyName = "Disk$n"; SerialNumber = $serial; IsOffline = $false; IsReadOnly = $false } }
        function Set-WrapperDomainJoin {
            # schaltet den Domaenen-Join in der runtime.json des Test-Mediums ein ('localhost' ist ueberall aufloesbar; 'nonexistent.invalid' nie)
            param($Wr, [string]$Name = 'localhost', [string]$Mode = 'windows', [string]$Prefix = '')
            $f = Join-Path $Wr.Root 'runtime.json'
            $o = Get-Content $f -Raw | ConvertFrom-Json
            $o.domainJoin.enabled = $true; $o.domainJoin.name = $Name; $o.domainJoin.ou = 'OU=Clients,DC=corp,DC=example,DC=com'
            $o.domainJoin.computerNameMode = $Mode; $o.domainJoin.computerNamePrefix = $Prefix
            $o | ConvertTo-Json -Depth 8 | Set-Content $f
        }
        function Invoke-WrapperTest {
            param($Wr, $Inputs, $Disks, [bool]$Optical = $true, $MediaDisks = @(), [string]$BiosSerial = '')
            $global:wt_serial = $BiosSerial
            $global:wt_q = New-Object System.Collections.Queue; foreach ($i in $Inputs) { $global:wt_q.Enqueue($i) }
            $global:wt_disks = $Disks; $global:wt_optical = $Optical; $global:wt_mediaDisks = $MediaDisks
            $global:wt_started = @(); $global:wt_xml = $null
            Mock Clear-Host { }
            Mock Get-Disk { $global:wt_disks }
            Mock Get-Volume { [pscustomobject]@{ DriveType = $(if ($global:wt_optical) { 'CD-ROM' } else { 'Removable' }) } }
            Mock Get-Partition { if ($global:wt_mediaDisks.Count -eq 0) { throw 'nicht ermittelbar' } else { $global:wt_mediaDisks | ForEach-Object { [pscustomobject]@{ DiskNumber = $_ } } } }
            Mock Get-CimInstance { [pscustomobject]@{ Model = 'Virtual Machine'; SystemSKUNumber = ''; SerialNumber = $global:wt_serial } }
            Mock Read-Host { param($Prompt, [switch]$AsSecureString) $v = if ($global:wt_q.Count) { $global:wt_q.Dequeue() } else { '' }; if ($AsSecureString) { ConvertTo-SecureString $v -AsPlainText -Force } else { $v } }
            Mock Start-Process {
                $global:wt_started += , $ArgumentList
                $p = [regex]::Match([string]$ArgumentList, '/unattend:"([^"]+)"').Groups[1].Value
                if (Test-Path $p) { $global:wt_xml = Get-Content $p -Raw }
                [pscustomobject]@{ ExitCode = 0 }
            }
            & $script:Wrapper -Root $Wr.Root -MediaDrive $Wr.Media -SetupExe (Join-Path $Wr.Root 'fake-setup.exe') *> $null
            $LASTEXITCODE
        }
        Set-Content (Join-Path ([System.IO.Path]::GetTempPath()) 'fake-setup.exe') ''
    }
    It 'richtige Bestaetigung (LOESCHEN) startet Setup mit gerendertem Unattend fuer die gewaehlte Platte' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        $code = Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '') -Disks @(New-Disk 0 'SAS' 128)
        $code | Should -Be 0
        @($global:wt_started).Count | Should -Be 1
        ([xml]$global:wt_xml).unattend | Should -Not -BeNullOrEmpty
        $global:wt_xml | Should -Match '<DiskID>0</DiskID>'
    }
    It 'Domaenen-Join: Konto + Kennwort aus der Abfrage landen nur in der Laufzeit-Unattend, nicht im Wrapper-Log; Datei wird geloescht' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w
        $code = Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '', 'svc-join', 'Geheim&1<x>', 'Geheim&1<x>') -Disks @(New-Disk 0 'SAS' 128)
        $code | Should -Be 0
        @($global:wt_started).Count | Should -Be 1
        $x = [xml]$global:wt_xml
        $ns = New-Object System.Xml.XmlNamespaceManager($x.NameTable); $ns.AddNamespace('u', 'urn:schemas-microsoft-com:unattend')
        $x.SelectSingleNode('//u:Identification/u:JoinDomain', $ns).InnerText | Should -Be 'localhost'
        $x.SelectSingleNode('//u:Identification/u:MachineObjectOU', $ns).InnerText | Should -Be 'OU=Clients,DC=corp,DC=example,DC=com'
        $x.SelectSingleNode('//u:Credentials/u:Username', $ns).InnerText | Should -Be 'svc-join'
        $x.SelectSingleNode('//u:Credentials/u:Password', $ns).InnerText | Should -Be 'Geheim&1<x>'
        $x.SelectSingleNode('//u:AutoLogon/u:Domain', $ns).InnerText | Should -Be '.'
        $log = Get-Content (Join-Path $w.Root 'wrapper.log') -Raw
        $log | Should -Not -Match 'Geheim'
        $log | Should -Not -Match 'svc-join'
        Test-Path (Join-Path $w.Root 'unattend.runtime.xml') | Should -BeFalse
    }
    It 'Domaenen-Join: DOMAIN\user setzt die Anmelde-Domaene des Kontos' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w
        Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '', 'ADMINDOM\svc-join', 'Geheim1!x', 'Geheim1!x') -Disks @(New-Disk 0 'SAS' 128) | Should -Be 0
        $x = [xml]$global:wt_xml
        $ns = New-Object System.Xml.XmlNamespaceManager($x.NameTable); $ns.AddNamespace('u', 'urn:schemas-microsoft-com:unattend')
        $x.SelectSingleNode('//u:Credentials/u:Domain', $ns).InnerText | Should -Be 'ADMINDOM'
        $x.SelectSingleNode('//u:Identification/u:JoinDomain', $ns).InnerText | Should -Be 'localhost'
    }
    It 'Domaenen-Join: abweichende Kennwort-Wiederholung wird nicht uebernommen (zweiter Versuch gilt)' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w
        Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '', 'svc-join', 'Falsch1!', 'Anders1!', 'svc-join', 'Richtig1!', 'Richtig1!') -Disks @(New-Disk 0 'SAS' 128) | Should -Be 0
        $x = [xml]$global:wt_xml
        $ns = New-Object System.Xml.XmlNamespaceManager($x.NameTable); $ns.AddNamespace('u', 'urn:schemas-microsoft-com:unattend')
        $x.SelectSingleNode('//u:Credentials/u:Password', $ns).InnerText | Should -Be 'Richtig1!'
    }
    It 'Domaenen-Join: leeres Konto = Installation ohne Join' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w
        Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '', '') -Disks @(New-Disk 0 'SAS' 128) | Should -Be 0
        @($global:wt_started).Count | Should -Be 1
        $global:wt_xml | Should -Not -Match 'UnattendedJoin'
        $global:wt_xml | Should -Not -Match '<Domain>'
    }
    It 'Domaenen-Join: Computername aus Seriennummer mit Praefix; unbrauchbare Seriennummer -> kein ComputerName' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w -Mode serial -Prefix 'LT-'
        Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '', '') -Disks @(New-Disk 0 'SAS' 128) -BiosSerial 'abc1234' | Should -Be 0
        $global:wt_xml | Should -Match '<ComputerName>LT-ABC1234</ComputerName>'
        $w2 = New-WrapperRoot; Set-Content (Join-Path $w2.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w2 -Mode serial -Prefix 'LT-'
        Invoke-WrapperTest -Wr $w2 -Inputs @('LOESCHEN', '', '') -Disks @(New-Disk 0 'SAS' 128) -BiosSerial 'To Be Filled By O.E.M.' | Should -Be 0
        $global:wt_xml | Should -Not -Match '<ComputerName>'
    }
    It 'Domaenen-Join: nicht aufloesbare Domaene + "n" bricht ab, bevor Setup startet' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''; Set-WrapperDomainJoin -Wr $w -Name 'nonexistent.invalid'
        $code = Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '', 'n') -Disks @(New-Disk 0 'SAS' 128)
        $code | Should -Be 2
        @($global:wt_started).Count | Should -Be 0
    }
    It 'USB-Stick als Disk 0: Wrapper waehlt die interne NVMe (Disk 1)' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        $code = Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '') -Disks @((New-Disk 0 'USB' 64), (New-Disk 1 'NVMe' 512), (New-Disk 2 'SATA' 1000)) -Optical $false -MediaDisks @(0)
        $code | Should -Be 0
        $global:wt_xml | Should -Match '<DiskID>1</DiskID>'
        $global:wt_xml | Should -Not -Match '<DiskID>0</DiskID>'
    }
    It 'dreimal falsche Eingabe: kein Setup, Exit 2' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        $code = Invoke-WrapperTest -Wr $w -Inputs @('nein', 'ja', 'j') -Disks @(New-Disk 0 'SAS' 128)
        $code | Should -Be 2
        @($global:wt_started).Count | Should -Be 0
    }
    It 'leere Eingabe (Abbruch): kein Setup, Exit 2' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        (Invoke-WrapperTest -Wr $w -Inputs @('') -Disks @(New-Disk 0 'SAS' 128)) | Should -Be 2
        @($global:wt_started).Count | Should -Be 0
    }
    It 'nur USB-Platte vorhanden: kein Setup, Exit 1' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        (Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN') -Disks @(New-Disk 0 'USB' 64)) | Should -Be 1
        @($global:wt_started).Count | Should -Be 0
    }
    It 'Medienplatte unbekannt und nicht optisch (USB-Stick): kein Setup, Exit 1 (fail-closed)' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        (Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '') -Disks @((New-Disk 0 'SCSI' 64), (New-Disk 1 'NVMe' 512)) -Optical $false -MediaDisks @()) | Should -Be 1
        @($global:wt_started).Count | Should -Be 0
    }
    It 'Seriennummern-Modus: nur die letzten 4 Zeichen bestaetigen' {
        $w = New-WrapperRoot -Mode 'type-serial-suffix'; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        (Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN') -Disks @(New-Disk 0 'NVMe' 512 'ABCD1234')) | Should -Be 2   # Wort reicht hier nicht
        $w2 = New-WrapperRoot -Mode 'type-serial-suffix'; Set-Content (Join-Path $w2.Root 'fake-setup.exe') ''
        (Invoke-WrapperTest -Wr $w2 -Inputs @('1234', '') -Disks @(New-Disk 0 'NVMe' 512 'ABCD1234')) | Should -Be 0
    }
    It 'das Zufallspasswort steht nirgends im Wrapper-Log' {
        $w = New-WrapperRoot; Set-Content (Join-Path $w.Root 'fake-setup.exe') ''
        Invoke-WrapperTest -Wr $w -Inputs @('LOESCHEN', '') -Disks @(New-Disk 0 'SAS' 128) | Out-Null
        $log = Get-Content (Join-Path $w.Root 'wrapper.log') -Raw
        $b64 = [regex]::Match($global:wt_xml, '<Value>([^<]+)</Value>').Groups[1].Value
        $b64 | Should -Not -BeNullOrEmpty
        $log | Should -Not -Match [regex]::Escape($b64)
        $log | Should -Match 'Wert nicht protokolliert'
    }
}

Describe 'Dell-Treiberpakete (Katalog, Auswahl, wichtigste Treiber)' {
    BeforeAll {
        $xml = New-Object System.Xml.XmlDocument; $xml.Load((Join-Path $script:Fixtures 'dell-catalog-sample.xml'))
        $script:Packs = ConvertFrom-DellCatalogXml -Xml $xml
    }
    It 'parst den echten Katalogausschnitt (Hash, URL, Modelle, Betriebssysteme)' {
        $p = $script:Packs | Where-Object { $_.FileName -like 'Latitude-5350*' }
        $p.Format | Should -Be 'exe'
        $p.Sha256 | Should -Match '^[0-9A-F]{64}$'
        $p.Url | Should -Match '^https://downloads\.dell\.com/FOLDER\d+M/1/Latitude-5350-.*\.exe$'
        @($p.Models | ForEach-Object SystemId) | Should -Contain '0CB5'
        $p.Os | Should -Contain 'Windows11|x64'
    }
    It 'findet das neueste Paket per System-ID oder Modellname; Windows-10-Fallback; kein Treffer = null' {
        (Find-DellDriverPack -Packs $script:Packs -SystemId '0CB5').Pack.FileName | Should -Match 'Latitude-5350'
        (Find-DellDriverPack -Packs $script:Packs -Model 'Latitude 5350').Pack.Format | Should -Be 'exe'
        $fb = Find-DellDriverPack -Packs $script:Packs -SystemId '04B4'   # nur Windows 10 im Katalog
        $fb.Fallback | Should -BeTrue; $fb.OsUsed | Should -Be 'Windows10'
        Find-DellDriverPack -Packs $script:Packs -SystemId 'FFFF' | Should -BeNullOrEmpty
    }
    It 'waehlt bei mehreren Paketen das neueste (Datum, dann Version)' {
        $mk = { param($v, $d) [pscustomobject]@{ FileName = "x$v"; Type = 'win'; Format = 'cab'; Os = @('Windows11|x64'); Models = @([pscustomobject]@{ Name = 'M'; SystemId = '0001' }); Date = [datetime]$d; DellVersion = $v; Release = "R$v" } }
        $packs = @((& $mk 'A00' '2024-01-01'), (& $mk 'A02' '2025-06-01'), (& $mk 'A01' '2025-06-01'))
        (Find-DellDriverPack -Packs $packs -SystemId '0001').Pack.DellVersion | Should -Be 'A02'
    }
    It 'nur x64: ARM64-Pakete werden nicht gewaehlt' {
        $arm = [pscustomobject]@{ FileName = 'arm'; Type = 'win'; Format = 'cab'; Os = @('Windows11|ARM64'); Models = @([pscustomobject]@{ Name = 'X'; SystemId = '0C69' }); Date = [datetime]'2026-01-01'; DellVersion = 'A01'; Release = 'r' }
        Find-DellDriverPack -Packs @($arm) -SystemId '0C69' | Should -BeNullOrEmpty
    }
    It 'WinPE-11-Paket und Modellliste' {
        (Find-DellWinPEPack -Packs $script:Packs).FileName | Should -Match '^WinPE11'
        @(Get-DellModelList -Packs $script:Packs | ForEach-Object Name) | Should -Contain 'Latitude 5350'
        @(Get-DellModelList -Packs $script:Packs -Filter '0CB7').Count | Should -BeGreaterThan 0
    }
    It 'Modell-ID und Aktualitaetspruefung' {
        ConvertTo-ModelId 'Latitude 5350 2-in-1' | Should -Be 'Latitude-5350-2-in-1'
        $pk = [pscustomobject]@{ Release = 'YCJ3W'; DellVersion = 'A12' }
        Test-DriverPackCurrent -Manifest ([pscustomobject]@{ source = 'dell'; dellRelease = 'YCJ3W'; dellVersion = 'A12' }) -Pack $pk | Should -BeTrue
        Test-DriverPackCurrent -Manifest ([pscustomobject]@{ source = 'dell'; dellRelease = 'YCJ3W'; dellVersion = 'A11' }) -Pack $pk | Should -BeFalse
        Test-DriverPackCurrent -Manifest ([pscustomobject]@{ source = 'manual'; dellRelease = 'YCJ3W'; dellVersion = 'A12' }) -Pack $pk | Should -BeFalse
        Test-DriverPackCurrent -Manifest $null -Pack $pk | Should -BeFalse
    }
    It 'Download: nur dell.com-Hosts, Pruefsumme muss stimmen' {
        InModuleScope WinImager {
            $bad = [pscustomobject]@{ Url = 'https://evil.example.com/a.cab'; FileName = 'a.cab'; Sha256 = ''; Md5 = ''; Size = 1 }
            { Save-DellPackFile -Pack $bad -Folder ([System.IO.Path]::GetTempPath()) } | Should -Throw '*Download-Host*'
            $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('dl-' + [guid]::NewGuid()); 
            $pack = [pscustomobject]@{ Url = 'https://downloads.dell.com/x/a.cab'; FileName = 'a.cab'; Sha256 = ('0' * 64); Md5 = ''; Size = 1 }
            Mock Invoke-WebRequest { Set-Content -LiteralPath $OutFile -Value 'daten' }
            { Save-DellPackFile -Pack $pack -Folder $dir } | Should -Throw '*Pruefsumme*'
            (Test-Path (Join-Path $dir 'a.cab')) | Should -BeFalse   # verworfen
            $good = [pscustomobject]@{ Url = 'https://downloads.dell.com/x/b.cab'; FileName = 'b.cab'; Sha256 = ''; Md5 = ''; Size = 1 }
            $good.Sha256 = (Get-FileHash -InputStream ([System.IO.MemoryStream]::new([System.Text.Encoding]::UTF8.GetBytes("daten`n"))) -Algorithm SHA256).Hash
            (Save-DellPackFile -Pack $good -Folder $dir) | Should -Match 'b\.cab$'
            Remove-Item $dir -Recurse -Force
        }
    }
    Context 'wichtigste Treiber nach INF-Klasse' {
        BeforeAll {
            $script:Pack = Join-Path ([System.IO.Path]::GetTempPath()) ('pk-' + [guid]::NewGuid().ToString('N'))
            $mk = { param($rel, $body) $d = Join-Path $script:Pack $rel; New-Item -ItemType Directory -Path $d -Force | Out-Null; Set-Content (Join-Path $d 'x.inf') $body; Set-Content (Join-Path $d 'x.sys') 'bin' }
            & $mk 'Storage/IRST' "[Version]`nSignature=`"`$WINDOWS NT`$`"`nClass=SCSIAdapter`nClassGuid={4D36E97B-E325-11CE-BFC1-08002BE10318}"
            & $mk 'Network/Intel-LAN' "; Kommentar`n[Version]`nClass = Net`nClassGUID={4D36E972-E325-11CE-BFC1-08002BE10318}"
            & $mk 'Chipset/ME' "[Version]`nClassGuid={4D36E97D-E325-11CE-BFC1-08002BE10318}"   # nur GUID -> System
            & $mk 'Video/Nvidia' "[Version]`nClass=Display"
            & $mk 'Audio/Realtek' "[Version]`nClass=MEDIA"
            & $mk 'Network/WLAN/sub' "[Version]`nClass=Net"
        }
        AfterAll { Remove-Item $script:Pack -Recurse -Force -ErrorAction SilentlyContinue }
        It 'liest Class= und faellt auf die ClassGuid zurueck' {
            (Get-InfClassInfo -Path (Join-Path $script:Pack 'Chipset/ME/x.inf')).Class | Should -Be 'System'
            (Get-InfClassInfo -Path (Join-Path $script:Pack 'Network/Intel-LAN/x.inf')).Class | Should -Be 'Net'
        }
        It 'waehlt nur Speicher/Netzwerk/Chipsatz, nicht Grafik/Audio' {
            $s = Select-EssentialDriverDirs -PackRoot $script:Pack -Classes @('SCSIAdapter', 'HDC', 'Net', 'System')
            $s.TotalInf | Should -Be 6
            $s.SelectedInf | Should -Be 4
            ($s.Dirs | ForEach-Object { Split-Path -Leaf $_ }) | Should -Not -Contain 'Nvidia'
            ($s.Dirs | ForEach-Object { Split-Path -Leaf $_ }) | Should -Not -Contain 'Realtek'
            ($s.Dirs | ForEach-Object { Split-Path -Leaf $_ }) | Should -Contain 'IRST'
        }
        It 'Klassenvergleich ohne Beachtung der Schreibweise, Konfig-Klassen steuern die Auswahl' {
            (Select-EssentialDriverDirs -PackRoot $script:Pack -Classes @('display')).SelectedInf | Should -Be 1
            (Select-EssentialDriverDirs -PackRoot $script:Pack -Classes @('Gibts')).Dirs.Count | Should -Be 0
        }
        It 'Kopieren: nur gewaehlte Ordner; ohne Treffer ganzes Paket; ohne essentialOnly alles' {
            InModuleScope WinImager -Parameters @{ Pack = $script:Pack } {
                param($Pack)
                Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
                $script:copied = @()
                Mock Invoke-Native { $script:copied += ($Arguments[0]); [pscustomobject]@{ ExitCode = 0; Output = @() } }
                $root = Split-Path -Parent $Pack
                $mkCfg = { param($only, $cls) [ordered]@{ root = $root; models = @([ordered]@{ id = 'M1'; path = (Split-Path -Leaf $Pack) }); essentialOnly = $only; essentialClasses = $cls } }
                Copy-DriverPacksToMedia -DriverConfig (& $mkCfg $true @('SCSIAdapter', 'Net', 'System', 'HDC')) -Root $root -MediaDir (Join-Path $root 'media-x')
                @($script:copied).Count | Should -Be 4                       # IRST, Intel-LAN, ME, WLAN/sub
                ($script:copied -join '|') | Should -Not -Match 'Nvidia|Realtek'
                $script:copied = @()
                Copy-DriverPacksToMedia -DriverConfig (& $mkCfg $true @('Gibts.Nicht')) -Root $root -MediaDir (Join-Path $root 'media-x')
                @($script:copied).Count | Should -Be 1                       # Fallback: ganzes Paket
                $script:copied = @()
                Copy-DriverPacksToMedia -DriverConfig (& $mkCfg $false @()) -Root $root -MediaDir (Join-Path $root 'media-x')
                @($script:copied).Count | Should -Be 1                       # essentialOnly aus: ganzes Paket
            }
        }
        It 'Konfig: essentialClasses duerfen bei aktivem essentialOnly nicht leer/ungueltig sein' {
            $c = Get-WinImagerDefaultConfig; $c.drivers.essentialClasses = @()
            (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'essentialClasses'
            $c.drivers.essentialClasses = @('Net; rm -rf')
            (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'gueltige INF-Klasse'
            (Get-WinImagerDefaultConfig).drivers.essentialOnly | Should -BeTrue
        }
    }
}

Describe 'Eigene Treiberpakete bleiben importierbar (Datei und Ordner) und scope je Modell' {
    It 'Ordner-Import: kopiert nach <Id>/pack, schreibt manifest, lehnt Ordner ohne INF ab' {
        InModuleScope WinImager {
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            $src = Join-Path ([System.IO.Path]::GetTempPath()) ('src-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $src | Out-Null
            $root = Join-Path ([System.IO.Path]::GetTempPath()) ('drv-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $root | Out-Null
            { Import-DriverFolder -SourceFolder $src -Id 'Eigen-1' -Match @('Eigen') -DriversRoot $root } | Should -Throw '*keine .inf*'
            Set-Content (Join-Path $src 'a.inf') "[Version]`nClass=Net"
            Mock Invoke-Native { [pscustomobject]@{ ExitCode = 0; Output = @() } }
            $r = Import-DriverFolder -SourceFolder $src -Id 'Eigen-1' -Match @('Eigen') -DriversRoot $root
            $r.id | Should -Be 'Eigen-1'
            (Get-Content (Join-Path $root 'Eigen-1/manifest.json') -Raw | ConvertFrom-Json).source | Should -Be 'manual-folder'
            { Import-DriverFolder -SourceFolder $src -Id 'ungueltig id!' -Match @('x') -DriversRoot $root } | Should -Throw '*Modell-ID*'
            Remove-Item $src, $root -Recurse -Force
        }
    }
    It 'Task-Skript kennt ImportFile und ImportFolder; GUI hat beide Import-Buttons' {
        $t = Get-Content (Join-Path $script:Root 'Invoke-DriverTask.ps1') -Raw
        $t | Should -Match "'ImportFile'"; $t | Should -Match "'ImportFolder'"
        $g = Get-Content (Join-Path $script:Root 'src/gui/Gui.ps1') -Raw
        $g | Should -Match 'Eigenes Paket \(CAB/EXE\) importieren'
        $g | Should -Match 'Eigenen Treiberordner importieren'
    }
    It 'scope je Modell: all kopiert ganz, essential filtert, Standard folgt essentialOnly' {
        $c = Get-WinImagerDefaultConfig
        $c.drivers.models = @([ordered]@{ id = 'A'; match = @('a'); path = 'A'; scope = 'sonstwas' })
        (@(Test-WinImagerConfig -Config $c) -join ' ') | Should -Match 'scope'
        $rows = ConvertTo-GridRows -Grid 'drivers' -Items @([ordered]@{ id = 'A'; match = @('a'); path = 'A'; scope = 'all' })
        (ConvertFrom-GridRows -Grid 'drivers' -Rows $rows)[0].scope | Should -Be 'all'
        InModuleScope WinImager {
            Set-WinImagerTools ([pscustomobject]@{ Dism = 'dism.exe' })
            $pack = Join-Path ([System.IO.Path]::GetTempPath()) ('sc-' + [guid]::NewGuid().ToString('N'))
            foreach ($x in @(@('Net', 'N'), @('Display', 'V'))) { $dd = Join-Path $pack $x[1]; New-Item -ItemType Directory $dd -Force | Out-Null; Set-Content (Join-Path $dd 'x.inf') "[Version]`nClass=$($x[0])" }
            $root = Split-Path -Parent $pack; $leaf = Split-Path -Leaf $pack
            $script:n = 0; Mock Invoke-Native { $script:n++; [pscustomobject]@{ ExitCode = 0; Output = @() } }
            $cfg = { param($scope, $only) [ordered]@{ root = $root; models = @([ordered]@{ id = 'M'; path = $leaf; scope = $scope }); essentialOnly = $only; essentialClasses = @('Net') } }
            $script:n = 0; Copy-DriverPacksToMedia -DriverConfig (& $cfg 'all' $true) -Root $root -MediaDir (Join-Path $root 'm1'); $script:n | Should -Be 1        # ganzes Paket trotz essentialOnly
            $script:n = 0; Copy-DriverPacksToMedia -DriverConfig (& $cfg 'essential' $false) -Root $root -MediaDir (Join-Path $root 'm2'); $script:n | Should -Be 1  # nur Net-Ordner
            $script:n = 0; Copy-DriverPacksToMedia -DriverConfig (& $cfg '' $true) -Root $root -MediaDir (Join-Path $root 'm3'); $script:n | Should -Be 1
            Remove-Item $pack -Recurse -Force
        }
    }
}

Describe 'Modernes Design (Hell/Dunkel)' {
    BeforeAll {
        function Get-Lum { param([string]$Hex) $h = $Hex.TrimStart('#'); $c = 0, 2, 4 | ForEach-Object { [Convert]::ToInt32($h.Substring($_, 2), 16) / 255 }; $f = $c | ForEach-Object { if ($_ -le 0.03928) { $_ / 12.92 } else { [math]::Pow(($_ + 0.055) / 1.055, 2.4) } }; 0.2126 * $f[0] + 0.7152 * $f[1] + 0.0722 * $f[2] }
        function Get-Contrast { param($A, $B) $x = Get-Lum $A; $y = Get-Lum $B; ([math]::Max($x, $y) + 0.05) / ([math]::Min($x, $y) + 0.05) }
        $script:Xaml = Join-Path $script:Root 'src/gui/Styles.xaml'
    }
    It 'Hell- und Dunkelpalette haben dieselben Schluessel und gueltige Hex-Farben' {
        $l = Get-ThemePalette -Name Light; $d = Get-ThemePalette -Name Dark
        @($l.Keys) | Should -Be @($d.Keys)
        foreach ($v in @($l.Values) + @($d.Values)) { $v | Should -Match '^#[0-9A-Fa-f]{6}$' }
    }
    It 'Styles.xaml ist wohlgeformt und verweist nur auf vorhandene Palette-Schluessel' {
        { [xml](Get-Content $script:Xaml -Raw) } | Should -Not -Throw
        $keys = Get-StyleBrushKeys -XamlPath $script:Xaml
        $keys.Count | Should -BeGreaterThan 8
        $pal = Get-ThemePalette -Name Light
        foreach ($k in $keys) { $pal.Contains($k) | Should -BeTrue -Because "Schluessel $k fehlt in der Palette" }
    }
    It 'Kontraste: Text auf allen Flaechen >= 4,5:1 (beide Designs), Akzent-Text >= 4,5:1' {
        foreach ($n in 'Light', 'Dark') {
            $p = Get-ThemePalette -Name $n
            foreach ($bg in 'BrushWindow', 'BrushSurface', 'BrushInput', 'BrushSurfaceAlt', 'BrushHover', 'BrushSelected') { (Get-Contrast $p.BrushText $p[$bg]) | Should -BeGreaterOrEqual 4.5 -Because "$n Text/$bg" }
            (Get-Contrast $p.BrushTextMuted $p.BrushSurface) | Should -BeGreaterOrEqual 4.5
            (Get-Contrast $p.BrushAccentText $p.BrushAccent) | Should -BeGreaterOrEqual 4.5
            (Get-Contrast $p.BrushAccent $p.BrushSurface) | Should -BeGreaterOrEqual 3.0
        }
    }
    It 'System-Design folgt Windows; ungueltige Werte fallen auf Hell zurueck' {
        Resolve-ThemeName -Preference 'System' -AppsUseLightTheme 0 | Should -Be 'Dark'
        Resolve-ThemeName -Preference 'System' -AppsUseLightTheme 1 | Should -Be 'Light'
        Resolve-ThemeName -Preference 'System' -AppsUseLightTheme $null | Should -Be 'Light'
        Resolve-ThemeName -Preference 'Dark' -AppsUseLightTheme 1 | Should -Be 'Dark'
        Resolve-ThemeName -Preference 'Quatsch' -AppsUseLightTheme 0 | Should -Be 'Dark'
    }
    It 'Einstellungen: tolerantes Einlesen' {
        (ConvertFrom-UiSettings -Json '{ "theme": "Dark" }').Theme | Should -Be 'Dark'
        (ConvertFrom-UiSettings -Json '{ "theme": "Pink" }').Theme | Should -Be 'System'
        (ConvertFrom-UiSettings -Json 'kaputt{').Theme | Should -Be 'System'
        (ConvertFrom-UiSettings -Json $null).Theme | Should -Be 'System'
    }
    It 'Gui nutzt die Styles NavListBox, NavItem, PrimaryButton - und sie existieren' {
        $x = Get-Content $script:Xaml -Raw; $g = Get-Content (Join-Path $script:Root 'src/gui/Gui.ps1') -Raw
        foreach ($k in 'NavListBox', 'NavItem', 'PrimaryButton') { $x | Should -Match "x:Key=`"$k`""; $g | Should -Match "'$k'" }
        $g | Should -Match 'Initialize-Theme'; $g | Should -Match 'Set-Theme'
    }
    It 'Navigation deckt jede Seite genau einmal ab' {
        $g = Get-Content (Join-Path $script:Root 'src/gui/Gui.ps1') -Raw
        foreach ($p in Get-GuiPages) { ([regex]::Matches($g, "@\('$($p.Id)', \[string\]\[char\]0x")).Count | Should -Be 1 -Because $p.Id }
    }
}

Describe 'GUI-Start mit Diagnose' {
    It 'Start-Gui.ps1 existiert, parst und prueft Language Mode, Richtlinien, Unblock und schreibt ein Log' {
        $p = Join-Path $script:Root 'Start-Gui.ps1'
        $e = $null; $t = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($p, [ref]$t, [ref]$e); $e.Count | Should -Be 0
        $txt = Get-Content $p -Raw
        foreach ($k in 'LanguageMode', 'Get-ExecutionPolicy', 'Unblock-File', 'gui-start.log', 'Read-Host') { $txt | Should -Match $k }
    }
    It 'Launcher rufen Start-Gui.ps1 auf (nicht direkt Gui.ps1) und lassen das Fenster bei Fehlern offen' {
        (Get-Content (Join-Path $script:Root 'Start-Gui.cmd') -Raw) | Should -Match 'Start-Gui\.ps1'
        (Get-Content (Join-Path $script:Root 'Start-Gui.cmd') -Raw) | Should -Match 'pause'
        (Get-Content (Join-Path $script:Root 'Start-Gui-Diagnose.cmd') -Raw) | Should -Match 'Start-Gui\.ps1'
    }
}

Describe 'GUI-Theme: Brushes werden direkt gesetzt (Regression: SetResourceReference/PSObject-Fehler)' {
    It 'weder Gui.ps1 noch Theme.ps1 verwenden SetResourceReference' {
        foreach ($f in 'src/gui/Gui.ps1', 'src/gui/Theme.ps1') { (Get-Content (Join-Path $script:Root $f) -Raw) | Should -Not -Match 'SetResourceReference' }
    }
    It 'Set-BrushRef existiert und Brushes werden als Roh-Objekt angelegt' {
        $t = Get-Content (Join-Path $script:Root 'src/gui/Theme.ps1') -Raw
        $t | Should -Match 'function Set-BrushRef'
        $t | Should -Match 'psobject\.BaseObject'
    }
}

Describe 'GUI-Theme: Set-BrushRef-Aufrufe sind syntaktisch korrekt (Typ-Literale in Klammern)' {
    It 'jeder -Property-Wert mit [Typ]::Member steht in Klammern (sonst wird er als Text uebergeben)' {
        foreach ($f in 'src/gui/Gui.ps1', 'src/gui/Theme.ps1') {
            $t = Get-Content (Join-Path $script:Root $f) -Raw
            $t | Should -Not -Match '-Property \[' -Because $f
        }
    }
}

Describe 'Dell-Katalog: Download-Pruefung und Entpacken' {
    BeforeAll {
        $script:CatTmp = Join-Path ([System.IO.Path]::GetTempPath()) ('winimager-cat-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $script:CatTmp | Out-Null
    }
    AfterAll { Remove-Item -LiteralPath $script:CatTmp -Recurse -Force -ErrorAction SilentlyContinue }
    It 'erkennt CAB-Dateien an der Signatur MSCF' {
        $ok = Join-Path $script:CatTmp 'ok.cab'; [System.IO.File]::WriteAllBytes($ok, [byte[]](0x4D, 0x53, 0x43, 0x46, 0, 0))
        $bad = Join-Path $script:CatTmp 'bad.cab'; Set-Content -LiteralPath $bad -Value '<html>Zugriff verweigert</html>'
        InModuleScope WinImager -Parameters @{ A = $ok; B = $bad } { param($A, $B) Test-CabSignature -Path $A | Should -BeTrue; Test-CabSignature -Path $B | Should -BeFalse }
    }
    It 'bricht mit klarer Meldung ab, wenn der Download keine CAB ist (Proxy-/Fehlerseite)' {
        $dir = Join-Path $script:CatTmp 'c1'
        InModuleScope WinImager -Parameters @{ Dir = $dir } {
            param($Dir)
            Mock Initialize-CatalogNetwork { }
            Mock Invoke-WebRequest { Set-Content -LiteralPath $OutFile -Value '<html>Anmeldung erforderlich</html>' }
            { Get-DellCatalog -CacheDir $Dir } | Should -Throw '*keine CAB-Datei*Anmeldung erforderlich*'
            Test-Path -LiteralPath (Join-Path $Dir 'DriverPackCatalog.cab') | Should -BeFalse
        }
    }
    It 'fehlende XML nach dem Entpacken ergibt eine Meldung mit Pfad statt eines nackten Dateinamens' {
        $dir = Join-Path $script:CatTmp 'c2'
        InModuleScope WinImager -Parameters @{ Dir = $dir } {
            param($Dir)
            Mock Initialize-CatalogNetwork { }
            Mock Invoke-WebRequest { [System.IO.File]::WriteAllBytes($OutFile, [byte[]](0x4D, 0x53, 0x43, 0x46, 0, 0)) }
            Mock Invoke-Native { [pscustomobject]@{ ExitCode = 0; Output = @() } }
            { Get-DellCatalog -CacheDir $Dir } | Should -Throw '*Dell-Katalog nicht vorhanden*DriverPackCatalog.xml*'
        }
    }
    It 'eigener CAB-Leser entpackt die echte, signierte Dell-CAB bytegenau (MSZIP, Reservebereich, angehaengte Signatur)' {
        $cab = Join-Path $script:Fixtures 'dell-driverpackcatalog-real.cab'; $dest = Join-Path $script:CatTmp 'own'
        InModuleScope WinImager -Parameters @{ Cab = $cab; Dest = $dest } {
            param($Cab, $Dest)
            $w = @(Expand-CabFile -CabPath $Cab -Destination $Dest -Name 'DriverPackCatalog.xml')
            $w.Count | Should -Be 1
            (Get-Item -LiteralPath $w[0]).Length | Should -Be 3423970
            (Get-FileHash -LiteralPath $w[0] -Algorithm SHA256).Hash | Should -Be '581CA5DBD1D4BE25DFEB4D6D0C1F7301D7FD8853A9751C24B0A66EB773D277C0'
            @(Expand-CabFile -CabPath $Cab -Destination (Join-Path $Dest 'x') -Name 'gibtsnicht.xml').Count | Should -Be 0
        }
    }
    It 'Get-DellCatalog liest die echte CAB ohne expand.exe und parst den kompletten Katalog' {
        $cab = Join-Path $script:Fixtures 'dell-driverpackcatalog-real.cab'; $dir = Join-Path $script:CatTmp 'real'
        $global:WinImagerRealCab = $cab
        InModuleScope WinImager -Parameters @{ Dir = $dir } {
            param($Dir)
            Mock Initialize-CatalogNetwork { }
            Mock Invoke-WebRequest { Copy-Item -LiteralPath $global:WinImagerRealCab -Destination $OutFile }
            Mock Invoke-Native { throw 'expand.exe darf nicht benoetigt werden' }
            $packs = Get-DellCatalog -CacheDir $Dir
            @($packs).Count | Should -BeGreaterThan 1000
            (Find-DellDriverPack -Packs $packs -Model 'Latitude 5350').Pack.Format | Should -Be 'exe'
            Should -Invoke Invoke-Native -Times 0 -Exactly
        }
    }
    It 'beschaedigte oder abgeschnittene CAB ergibt einen Fehler statt Absturz oder Endlosschleife' {
        $src = [System.IO.File]::ReadAllBytes((Join-Path $script:Fixtures 'dell-driverpackcatalog-real.cab'))
        $cut = Join-Path $script:CatTmp 'cut.cab'; [System.IO.File]::WriteAllBytes($cut, $src[0..50000])
        $bad = $src.Clone(); for ($i = 60000; $i -lt 60400; $i++) { $bad[$i] = [byte](($bad[$i] + 77) % 256) }
        $flip = Join-Path $script:CatTmp 'flip.cab'; [System.IO.File]::WriteAllBytes($flip, $bad)
        InModuleScope WinImager -Parameters @{ Cut = $cut; Flip = $flip; Dest = (Join-Path $script:CatTmp 'badout') } {
            param($Cut, $Flip, $Dest)
            { Expand-CabFile -CabPath $Cut -Destination $Dest } | Should -Throw
            { Expand-CabFile -CabPath $Flip -Destination $Dest } | Should -Throw
        }
    }
    It 'faellt auf vollstaendiges Entpacken zurueck, wenn die XML anders benannt ist' {
        $dir = Join-Path $script:CatTmp 'c3'
        $fixture = Join-Path $script:Fixtures 'dell-catalog-sample.xml'
        InModuleScope WinImager -Parameters @{ Dir = $dir; Fx = $fixture } {
            param($Dir, $Fx)
            $global:WinImagerCatFx = $Fx
            Mock Initialize-CatalogNetwork { }
            Mock Invoke-WebRequest { [System.IO.File]::WriteAllBytes($OutFile, [byte[]](0x4D, 0x53, 0x43, 0x46, 0, 0)) }
            Mock Invoke-Native {
                # erster Aufruf (gezielt): nichts; zweiter (-F:*): andere Datei im Zielordner
                if ($Arguments -contains '-F:*') { Copy-Item -LiteralPath $global:WinImagerCatFx -Destination (Join-Path $Arguments[-1].Trim('"') 'Katalog.xml') }
                [pscustomobject]@{ ExitCode = 0; Output = @() }
            }
            @(Get-DellCatalog -CacheDir $Dir).Count | Should -BeGreaterThan 0
        }
    }
}

Describe 'Sprachauswahl (Katalog, Quelle, Auswahllisten)' {
    It 'Sprachkatalog: eindeutige Tags, gueltiges Tastaturformat, passt zur Konfigurationspruefung' {
        $cat = @(Get-LanguageCatalog)
        $cat.Count | Should -BeGreaterThan 25
        @($cat | Select-Object -ExpandProperty Tag -Unique).Count | Should -Be $cat.Count
        foreach ($c in $cat) { $c.Tag | Should -Match '^[a-z]{2,3}(-[A-Za-z0-9]+)+$'; $c.Keyboard | Should -Match '^[0-9A-F]{4}:[0-9A-F]{8}$' }
        ($cat | Where-Object Tag -eq 'de-DE').Keyboard | Should -Be '0407:00000407'
    }
    It 'normalisiert Sprach-Tags aus Dateinamen' {
        ConvertTo-LanguageTag 'de-de' | Should -Be 'de-DE'
        ConvertTo-LanguageTag 'sr-latn-rs' | Should -Be 'sr-Latn-RS'
        ConvertTo-LanguageTag 'zh-CN' | Should -Be 'zh-CN'
    }
    It 'liest Sprachpakete und FoDs aus Dateinamen (Architektur gefiltert, Fremdes ignoriert)' {
        $names = @('Microsoft-Windows-Client-Language-Pack_x64_de-de.cab', 'Microsoft-Windows-Client-Language-Pack_x64_en-us.cab', 'Microsoft-Windows-Client-Language-Pack_arm64_fr-fr.cab',
            'Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~.cab', 'Microsoft-Windows-LanguageFeatures-OCR-de-de-Package~31bf3856ad364e35~amd64~~.cab',
            'Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~arm64~~.cab', 'irgendwas.cab')
        $r = Get-LanguageSourceFiles -FileNames $names
        @($r.Languages) | Should -Be @('de-DE', 'en-US')
        @($r.Fods['de-DE']) | Should -Be @('Basic', 'OCR')
        $r.Fods.ContainsKey('fr-FR') | Should -BeFalse
        @((Get-LanguageSourceFiles -FileNames $names -Architecture arm64).Languages) | Should -Be @('fr-FR')
        @((Get-LanguageSourceFiles -FileNames @()).Languages).Count | Should -Be 0
    }
    It 'Get-LanguageSource liest einen Ordner (ohne ISO)' {
        $d = Join-Path ([System.IO.Path]::GetTempPath()) ('lang-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path (Join-Path $d 'LanguagesAndOptionalFeatures') -Force | Out-Null
        try {
            Set-Content (Join-Path $d 'LanguagesAndOptionalFeatures/Microsoft-Windows-Client-Language-Pack_x64_it-it.cab') 'x'
            @((Get-LanguageSource -Path $d).Languages) | Should -Be @('it-IT')
            { Get-LanguageSource -Path (Join-Path $d 'gibtsnicht') } | Should -Throw '*Nicht gefunden*'
        }
        finally { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It 'Auswahlliste: ohne Quelle gaengige Sprachen, mit Quelle nur vorhandene (Klartextnamen, unbekannte als Tag)' {
        @(Get-LanguageChoices).Count | Should -BeGreaterThan 25
        $l = @(Get-LanguageChoices -Available @('de-DE', 'xx-YY'))
        $l.Count | Should -Be 2
        $l[0].Text | Should -Be 'Deutsch (Deutschland)   [de-DE]'; $l[1].Name | Should -Be 'xx-YY'
        @(Get-LanguageChoices -Include @('qq-QQ') | Where-Object Tag -eq 'qq-QQ').Count | Should -Be 1
    }
    It 'Zeitzonen enthalten immer W. Europe Standard Time mit Klartext' {
        $z = @(Get-TimeZoneChoices)
        ($z | Where-Object Id -eq 'W. Europe Standard Time').Text | Should -Match 'W\. Europe Standard Time'
    }
}

Describe 'Image-Einstellungen: Plan (Registry/Richtlinien), Validierung, Energie, Standard-Apps' {
    BeforeEach { $script:C = Get-WinImagerDefaultConfig }
    It 'Standardwerte aendern nichts: kein Registry-Eintrag, keine Energiebefehle, gueltige Konfiguration' {
        @(Get-ImageRegistryPlan -Settings $script:C.settings).Count | Should -Be 0
        @(Get-PowerCommandPlan -Power $script:C.settings.power).Count | Should -Be 0
        @(Test-WinImagerConfig -Config $script:C).Count | Should -Be 0
    }
    It 'Telemetrie-Stufen werden auf AllowTelemetry 0-3 abgebildet' {
        foreach ($pair in @(@('security', 0), @('basic', 1), @('enhanced', 2), @('full', 3))) {
            $script:C.settings.telemetry.level = $pair[0]
            $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
            $e.Count | Should -Be 1
            $e[0].Name | Should -Be 'AllowTelemetry'; $e[0].Value | Should -Be $pair[1]; $e[0].Hive | Should -Be 'SOFTWARE'
            $e[0].Path | Should -Be 'Policies\Microsoft\Windows\DataCollection'
        }
    }
    It 'Datenschutz-Schalter erzeugen genau die erwarteten Richtlinien (HKLM und Default-Benutzer getrennt)' {
        $script:C.settings.privacy.disableAdvertisingId = $true
        $script:C.settings.privacy.disableActivityHistory = $true
        $script:C.settings.privacy.disableTailoredExperiences = $true
        $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        ($e | Where-Object Name -eq 'DisabledByGroupPolicy').Value | Should -Be 1
        @($e | Where-Object { $_.Source -eq 'privacy.disableActivityHistory' }).Count | Should -Be 3
        (@($e | Where-Object { $_.Source -eq 'privacy.disableActivityHistory' } | ForEach-Object Value | Select-Object -Unique)) | Should -Be @(0)
        ($e | Where-Object Name -eq 'DisableTailoredExperiencesWithDiagnosticData').Hive | Should -Be 'DEFAULT'
        $script:C.settings.privacy.disableConsumerContent = $true
        $e2 = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        @($e2 | Where-Object { $_.Source -eq 'privacy.disableConsumerContent' -and $_.Hive -eq 'DEFAULT' }).Count | Should -BeGreaterThan 8
    }
    It 'Widgets und OneDrive-Sync: je eine Richtlinie (uebernommen aus PR 3)' {
        $script:C.settings.privacy.disableWidgets = $true; $script:C.settings.privacy.disableOneDriveSync = $true
        $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        $e.Count | Should -Be 2
        ($e | Where-Object Name -eq 'AllowNewsAndInterests').Value | Should -Be 0
        ($e | Where-Object Name -eq 'AllowNewsAndInterests').Path | Should -Be 'Policies\Microsoft\Dsh'
        ($e | Where-Object Name -eq 'DisableFileSyncNGSC').Value | Should -Be 1
    }
    It 'Edge: Startseite, Startverhalten (URL-Liste) und Weiteres nur bei aktiviertem Abschnitt' {
        $script:C.settings.edge.homepage = 'https://intranet.example.com'; $script:C.settings.edge.startupMode = 'homepage'
        @(Get-ImageRegistryPlan -Settings $script:C.settings).Count | Should -Be 0      # enabled = false
        $script:C.settings.edge.enabled = $true; $script:C.settings.edge.hideFirstRun = $true
        $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        ($e | Where-Object Name -eq 'HomepageLocation').Value | Should -Be 'https://intranet.example.com'
        ($e | Where-Object Name -eq 'RestoreOnStartup').Value | Should -Be 4
        ($e | Where-Object { $_.Path -like '*RestoreOnStartupURLs' }).Name | Should -Be '1'
        ($e | Where-Object Name -eq 'HideFirstRunExperience').Value | Should -Be 1
        $script:C.settings.edge.startupMode = 'newtab'
        (@(Get-ImageRegistryPlan -Settings $script:C.settings) | Where-Object Name -eq 'RestoreOnStartup').Value | Should -Be 5
    }
    It 'BitLocker-Vorbereitung: nur Richtlinien (Staerke 6/7, optional PreventDeviceEncryption), keine Verschluesselung' {
        $script:C.settings.bitlocker.prepare = $true
        $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        @($e | Where-Object { $_.Name -like 'EncryptionMethodWithXts*' }).Count | Should -Be 3
        (@($e | Where-Object { $_.Name -like 'EncryptionMethodWithXts*' } | ForEach-Object Value | Select-Object -Unique)) | Should -Be @(7)
        @($e | Where-Object Name -eq 'PreventDeviceEncryption').Count | Should -Be 0
        $script:C.settings.bitlocker.encryptionMethod = 'XtsAes128'; $script:C.settings.bitlocker.preventAutoDeviceEncryption = $true
        $e2 = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        (@($e2 | Where-Object { $_.Name -like 'EncryptionMethodWithXts*' } | ForEach-Object Value | Select-Object -Unique)) | Should -Be @(6)
        ($e2 | Where-Object Name -eq 'PreventDeviceEncryption').Hive | Should -Be 'SYSTEM'
        ($e2 | Where-Object Name -eq 'PreventDeviceEncryption').OnlineKey | Should -Be 'HKLM:\SYSTEM\CurrentControlSet\Control\BitLocker'
        (Get-Content (Join-Path $script:Root 'src/lib/ImageSettings.ps1') -Raw) | Should -Not -Match '(?i)Enable-BitLocker|manage-bde|RecoveryPassword'
    }
    It 'Eigene Registry-Werte: HKLM nur SOFTWARE/SYSTEM, HKCU = Default-Benutzer, Zahlen werden typisiert' {
        $script:C.settings.registry = @(
            [ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\WinImager\Test'; name = 'A'; type = 'DWord'; value = '5' },
            [ordered]@{ hive = 'HKLM'; path = 'SYSTEM\CurrentControlSet\Services\X'; name = 'B'; type = 'String'; value = 'x' },
            [ordered]@{ hive = 'HKCU'; path = 'Software\WinImager'; name = 'C'; type = 'String'; value = 'y' })
        @(Test-WinImagerConfig -Config $script:C).Count | Should -Be 0
        $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        $e.Count | Should -Be 3
        $e[0].Value | Should -BeOfType [long]; $e[0].Hive | Should -Be 'SOFTWARE'
        $e[1].Hive | Should -Be 'SYSTEM'; $e[1].Path | Should -Be 'ControlSet001\Services\X'
        $e[2].Hive | Should -Be 'DEFAULT'
        ConvertTo-RegistryTarget -Hive 'HKLM' -Path 'SAM\SAM\Domains' | Should -BeNullOrEmpty
        ConvertTo-RegistryTarget -Hive 'HKEY_USERS' -Path 'x' | Should -BeNullOrEmpty
    }
    It 'Validierung meldet unzulaessige Werte mit klaren Meldungen' {
        $script:C.settings.telemetry.level = 'alles'
        $script:C.settings.edge.homepage = 'javascript:alert(1)'; $script:C.settings.edge.startupMode = 'homepage'; $script:C.settings.edge.enabled = $true
        $script:C.settings.defaultApps.associationsFile = 'a.xml'; $script:C.settings.defaultApps.associations = @('.pdf|X')
        $script:C.settings.power.monitorTimeoutMin = 99999
        $script:C.settings.registry = @([ordered]@{ hive = 'HKLM'; path = 'SAM\X'; name = ''; type = 'Binary'; value = 'x' }, [ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\X'; name = 'N'; type = 'DWord'; value = 'abc' })
        $script:C.settings.bitlocker.prepare = $true; $script:C.features.disable = @('BitLocker')
        $m = (@(Test-WinImagerConfig -Config $script:C)) -join "`n"
        $m | Should -Match 'settings.telemetry.level'; $m | Should -Match 'http\(s\)-Adresse'
        $m | Should -Match 'entweder associationsFile ODER'; $m | Should -Match 'monitorTimeoutMin'
        $m | Should -Match 'nicht erlaubt'; $m | Should -Match 'name fehlt'; $m | Should -Match 'type muss'; $m | Should -Match 'Ganzzahl'
        $m | Should -Match 'bitlocker.prepare'
        $script:C.settings.privacy.nichtVorhanden = $true
        (@(Test-WinImagerConfig -Config $script:C) -join "`n") | Should -Match "settings.privacy.nichtVorhanden"
    }
    It 'Energie: powercfg-Befehle fuer Schema, Timeouts, Ruhezustand und Deckel; Schnellstart als Registry-Wert' {
        $script:C.settings.power.enabled = $true; $script:C.settings.power.scheme = 'highPerformance'
        $script:C.settings.power.monitorTimeoutMin = 15; $script:C.settings.power.sleepTimeoutMin = 0
        $script:C.settings.power.hibernate = 'off'; $script:C.settings.power.lidCloseAction = 'sleep'; $script:C.settings.power.fastStartup = 'off'
        $cmd = @(Get-PowerCommandPlan -Power $script:C.settings.power) | ForEach-Object { $_ -join ' ' }
        $cmd[0] | Should -Be '/setactive SCHEME_MIN'
        $cmd | Should -Contain '/change monitor-timeout-ac 15'; $cmd | Should -Contain '/change standby-timeout-dc 0'
        $cmd | Should -Contain '/hibernate off'; $cmd | Should -Contain '/setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION 1'
        $cmd[-1] | Should -Be '/setactive SCHEME_CURRENT'
        $e = @(Get-ImageRegistryPlan -Settings $script:C.settings)
        $e.Count | Should -Be 1; $e[0].Name | Should -Be 'HiberbootEnabled'; $e[0].Value | Should -Be 0
        $script:C.settings.power.enabled = $false
        @(Get-PowerCommandPlan -Power $script:C.settings.power).Count | Should -Be 0
    }
    It 'Standard-Apps: XML wird erzeugt und maskiert; ungueltige Zeilen werden abgelehnt' {
        $x = [xml](New-DefaultAppAssociationsXml -Lines @('.pdf|AcroExch.Document.DC|Adobe Acrobat', 'mailto|Outlook.URL.mailto.15|Outlook', 'kaputt'))
        @($x.DefaultAssociations.Association).Count | Should -Be 2
        $x.DefaultAssociations.Association[0].Identifier | Should -Be '.pdf'
        Test-AssociationLine -Line '.pdf|AcroExch.Document.DC|Adobe Acrobat' | Should -BeTrue
        Test-AssociationLine -Line '.pdf|X|Name "evil" <x>' | Should -BeFalse
        Test-AssociationLine -Line 'pdf' | Should -BeFalse
        Test-AssociationLine -Line '../x|Prog|N' | Should -BeFalse
    }
    It 'Verifikationsdaten fuers Manifest: nur eingebaute HKLM-Werte, Schema-GUID, Layout-Dateien' {
        $script:C.settings.telemetry.level = 'basic'; $script:C.settings.privacy.disableTailoredExperiences = $true
        $script:C.settings.power.enabled = $true; $script:C.settings.power.scheme = 'balanced'; $script:C.settings.startMenu.layoutFile = 'x.json'
        $script:C.settings.registry = @([ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\Geheim'; name = 'N'; type = 'String'; value = 'wert' })
        $v = Get-SettingsVerification -Settings $script:C.settings
        @($v.registry).Count | Should -Be 1
        $v.registry[0].key | Should -Be 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection'
        $v.powerSchemeGuid | Should -Be '381b4222-f694-41f0-9685-ff5bb260df2e'
        @($v.startMenuFiles) | Should -Be @('LayoutModification.json')
        (ConvertTo-Json $v -Depth 5) | Should -Not -Match 'Geheim'
    }
}

Describe 'Image-Einstellungen: Anwenden im gemounteten Image (Hives, DISM, Layout-Dateien)' {
    BeforeEach {
        $script:Mnt = Join-Path ([System.IO.Path]::GetTempPath()) ('mnt-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $script:Mnt | Out-Null
        $script:Rt = Join-Path ([System.IO.Path]::GetTempPath()) ('rt-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $script:Rt | Out-Null
        $global:WinImagerHiveLog = New-Object System.Collections.ArrayList
        $global:WinImagerFailSet = $false
    }
    AfterEach { Remove-Item -LiteralPath $script:Mnt, $script:Rt -Recurse -Force -ErrorAction SilentlyContinue }
    It 'laedt jeden benoetigten Hive einmal, schreibt alle Werte und entlaedt in umgekehrter Reihenfolge' {
        InModuleScope WinImager -Parameters @{ Mnt = $script:Mnt } {
            param($Mnt)
            Mock Mount-OfflineHive { [void]$global:WinImagerHiveLog.Add("load $Name") }
            Mock Dismount-OfflineHive { [void]$global:WinImagerHiveLog.Add("unload $Name") }
            Mock Set-OfflineRegistryValue { [void]$global:WinImagerHiveLog.Add("set $HiveName $Name") }
            $plan = @(
                [pscustomobject]@{ Hive = 'SOFTWARE'; Path = 'a'; Name = 'n1'; Kind = 'DWord'; Value = 1; Source = 't' },
                [pscustomobject]@{ Hive = 'DEFAULT'; Path = 'b'; Name = 'n2'; Kind = 'DWord'; Value = 1; Source = 't' },
                [pscustomobject]@{ Hive = 'SOFTWARE'; Path = 'a'; Name = 'n3'; Kind = 'DWord'; Value = 1; Source = 't' })
            (Invoke-OfflineRegistryPlan -MountDir $Mnt -Plan $plan) | Should -Be 3
        }
        $l = @($global:WinImagerHiveLog)
        @($l | Where-Object { $_ -like 'load *' }).Count | Should -Be 2
        $l[0] | Should -Be 'load TLR_SOFTWARE'; $l[1] | Should -Be 'load TLR_DEFAULT'
        $l[-2] | Should -Be 'unload TLR_DEFAULT'; $l[-1] | Should -Be 'unload TLR_SOFTWARE'
    }
    It 'entlaedt die Hives auch dann, wenn das Schreiben fehlschlaegt (sonst laesst sich das Image nicht speichern)' {
        InModuleScope WinImager -Parameters @{ Mnt = $script:Mnt } {
            param($Mnt)
            Mock Mount-OfflineHive { [void]$global:WinImagerHiveLog.Add("load $Name") }
            Mock Dismount-OfflineHive { [void]$global:WinImagerHiveLog.Add("unload $Name") }
            Mock Set-OfflineRegistryValue { throw 'Schreibfehler' }
            $plan = @([pscustomobject]@{ Hive = 'SYSTEM'; Path = 'a'; Name = 'n'; Kind = 'DWord'; Value = 1; Source = 't' })
            { Invoke-OfflineRegistryPlan -MountDir $Mnt -Plan $plan } | Should -Throw '*Schreibfehler*'
        }
        @($global:WinImagerHiveLog) | Should -Be @('load TLR_SYSTEM', 'unload TLR_SYSTEM')
    }
    It 'Install-ImageSettings: Registry, DISM-Import der Standard-Apps und Layout-Dateien; Werte stehen nicht im Log' {
        $lay = Join-Path $script:Rt 'layout.json'; Set-Content -LiteralPath $lay -Value '{"pinnedList":[]}'
        $global:WinImagerDismArgs = @()
        InModuleScope WinImager -Parameters @{ Mnt = $script:Mnt; Rt = $script:Rt; Lay = $lay } {
            param($Mnt, $Rt, $Lay)
            Mock Invoke-OfflineRegistryPlan { @($Plan).Count }
            Mock Invoke-Dism { $global:WinImagerDismArgs = @($Arguments); [pscustomobject]@{ ExitCode = 0; Output = @() } }
            $cfg = Get-WinImagerDefaultConfig
            $cfg.settings.telemetry.level = 'basic'
            $cfg.settings.defaultApps.associations = @('.pdf|AcroExch.Document.DC|Adobe Acrobat')
            $cfg.settings.startMenu.layoutFile = $Lay
            $r = Install-ImageSettings -MountDir $Mnt -Config $cfg -Root $Rt -WorkDir $Rt
            $r.registryEntries | Should -Be 1; $r.defaultApps | Should -BeTrue
            Test-Path (Join-Path $Mnt 'Users\Default\AppData\Local\Microsoft\Windows\Shell\LayoutModification.json') | Should -BeTrue
            Test-Path (Join-Path $Rt 'defaultapps.xml') | Should -BeTrue
        }
        ($global:WinImagerDismArgs -join ' ') | Should -Match '/Import-DefaultAppAssociations:'
        ($global:WinImagerDismArgs -join ' ') | Should -Match '/Image:'
    }
    It 'fehlende Layout- oder Standard-Apps-Datei bricht den Build mit klarer Meldung ab' {
        InModuleScope WinImager -Parameters @{ Mnt = $script:Mnt; Rt = $script:Rt } {
            param($Mnt, $Rt)
            Mock Invoke-OfflineRegistryPlan { 0 }
            $cfg = Get-WinImagerDefaultConfig; $cfg.settings.startMenu.layoutFile = 'gibtsnicht.json'
            { Install-ImageSettings -MountDir $Mnt -Config $cfg -Root $Rt -WorkDir $Rt } | Should -Throw '*Layout-Datei fehlt*'
            $cfg2 = Get-WinImagerDefaultConfig; $cfg2.settings.defaultApps.associationsFile = 'gibtsnicht.xml'
            { Install-ImageSettings -MountDir $Mnt -Config $cfg2 -Root $Rt -WorkDir $Rt } | Should -Throw '*Standard-Apps*fehlt*'
        }
    }
    It 'Payload enthaelt Energiebefehle und Einstellungs-Zusammenfassung (ohne Werte)' {
        $cfg = Get-WinImagerDefaultConfig
        $cfg.settings.power.enabled = $true; $cfg.settings.power.scheme = 'balanced'; $cfg.settings.registry = @([ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\Geheim'; name = 'N'; type = 'String'; value = 'wertGeheim' })
        $pc = New-PayloadConfig -Config $cfg
        $pc.version | Should -Be 3
        @($pc.power.commands).Count | Should -Be 1
        @($pc.power.commands[0].args) | Should -Be @('/setactive', 'SCHEME_BALANCED')
        $pc.settings.registryEntries | Should -Be 1
        (ConvertTo-Json $pc -Depth 8) | Should -Not -Match 'wertGeheim'
    }
    It 'PostSetup fuehrt die Energiebefehle aus, zaehlt Erfolge/Fehler und stoppt bei Fehlern nicht' {
        if (-not $env:ProgramData) { $env:ProgramData = [System.IO.Path]::GetTempPath() }
        . (Join-Path $script:Root 'src/payload/Invoke-WinImagerPostSetup.ps1')
        $global:WinImagerPcCalls = New-Object System.Collections.ArrayList
        $runner = { param($a) [void]$global:WinImagerPcCalls.Add(($a -join ' ')); if ($a[0] -eq '/hibernate') { 1 } else { 0 } }
        $cmds = @([pscustomobject]@{ args = @('/setactive', 'SCHEME_BALANCED') }, [pscustomobject]@{ args = @('/hibernate', 'off') }, [pscustomobject]@{ args = @('/change', 'standby-timeout-ac', '0') })
        $r = Invoke-PowerCommands -Commands $cmds -Runner $runner
        $r.planned | Should -Be 3; $r.ok | Should -Be 2; $r.failed | Should -Be 1
        @($global:WinImagerPcCalls).Count | Should -Be 3
        @($r.commands)[1].exitCode | Should -Be 1
        (Invoke-PowerCommands -Commands @() -Runner $runner).planned | Should -Be 0
    }
}

Describe 'Smoke-Test: Urteil, Test-ISO-Ableitung, Auswertung, Orchestrierung' {
    It 'Urteil: nur wenn alle Pruefungen PASS sind und mindestens eine existiert' {
        Get-SmokeTestVerdict -Checks @() | Should -Be 'Nicht ausgefuehrt'
        Get-SmokeTestVerdict -Checks @([pscustomobject]@{ Result = 'PASS' }, [pscustomobject]@{ Result = 'PASS' }) | Should -Be 'Bestanden'
        Get-SmokeTestVerdict -Checks @([pscustomobject]@{ Result = 'PASS' }, [pscustomobject]@{ Result = 'FAIL' }) | Should -Be 'Durchgefallen'
        Get-SmokeTestVerdict -Checks @([pscustomobject]@{ Result = 'SKIP' }) | Should -Be 'Durchgefallen'
    }
    It 'Exitcode: 3 bei Durchgefallen und bei Nicht ausgefuehrt+required; sonst 0' {
        Get-SmokeExitCode -Verdict 'Bestanden' -Required $true | Should -Be 0
        Get-SmokeExitCode -Verdict 'Durchgefallen' -Required $false | Should -Be 3
        Get-SmokeExitCode -Verdict 'Nicht ausgefuehrt' -Required $true | Should -Be 3
        Get-SmokeExitCode -Verdict 'Nicht ausgefuehrt' -Required $false | Should -Be 0
        Get-SmokeExitCode -Verdict '' -Required $true | Should -Be 3
        Get-SmokeExitCode -Verdict '' -Required $false | Should -Be 0
    }
    It 'Test-ISO: runtime.json und Manifest aendern NUR Bestaetigung und Passwortquelle' {
        $rt = New-RuntimeConfig -Config (Get-WinImagerDefaultConfig)
        $orig = ConvertTo-Json -InputObject $rt -Depth 8
        $mod = ConvertFrom-Json (ConvertTo-SmokeRuntimeJson -Json $orig)
        $mod.safety.confirmationMode | Should -Be 'type-word'; $mod.account.passwordSource | Should -Be 'prompt-at-install'
        $o = ConvertFrom-Json $orig
        $mod.languages.base | Should -Be $o.languages.base; $mod.account.name | Should -Be $o.account.name; $mod.disk.efiMb | Should -Be $o.disk.efiMb
        $mf = ConvertFrom-Json (ConvertTo-SmokeManifest -Json '{"wrapper":{"confirmationMode":"type-serial-suffix","passwordSource":"random-at-install","accountName":"X"},"iso":{"file":"a.iso"}}')
        $mf.wrapper.confirmationMode | Should -Be 'type-word'; $mf.wrapper.accountName | Should -Be 'X'; $mf.smokeTestIso | Should -BeTrue
    }
    It 'Test-ISO: Domaenen-Join wird abgeschaltet (Test hat keine Domaene, Wrapper wuerde warten)' {
        $c = Get-WinImagerDefaultConfig; $c.phase2.enabled = $true; $c.phase2.mode = 'domain'; $c.phase2.domain.name = 'corp.example.com'
        $orig = ConvertTo-Json -InputObject (New-RuntimeConfig -Config $c) -Depth 8
        (ConvertFrom-Json $orig).domainJoin.enabled | Should -BeTrue
        (ConvertFrom-Json (ConvertTo-SmokeRuntimeJson -Json $orig)).domainJoin.enabled | Should -BeFalse
        $mf = ConvertFrom-Json (ConvertTo-SmokeManifest -Json '{"wrapper":{"confirmationMode":"type-serial-suffix","passwordSource":"random-at-install","domainJoin":true},"iso":{"file":"a.iso"}}')
        $mf.wrapper.domainJoin | Should -BeFalse
        $c.safety.confirmationMode = 'type-word'; $c.account.passwordSource = 'prompt-at-install'
        Test-SmokeIsoEligible -Config $c | Should -BeFalse   # mit Join ist die Produktiv-ISO nicht direkt testbar
    }
    It 'Test-ISO-Eignung der Produktiv-ISO' {
        $c = Get-WinImagerDefaultConfig
        Test-SmokeIsoEligible -Config $c | Should -BeFalse
        $c.safety.confirmationMode = 'type-word'; $c.account.passwordSource = 'prompt-at-install'
        Test-SmokeIsoEligible -Config $c | Should -BeTrue
    }
    It 'Medienbaum-Spiegel: Hardlinks fuer alles ausser boot.wim, die echt kopiert wird (Produktiv-Datei bleibt unberuehrt)' {
        $d = Join-Path ([System.IO.Path]::GetTempPath()) ('lnk-' + [guid]::NewGuid().ToString('N'))
        $src = Join-Path $d 'media'; $srcSources = Join-Path $src 'sources'; $srcBoot = Join-Path $src 'boot'
        New-Item -ItemType Directory -Path $srcSources -Force | Out-Null; New-Item -ItemType Directory -Path $srcBoot -Force | Out-Null
        Set-Content (Join-Path $srcSources 'boot.wim') 'ORIGINAL'; Set-Content (Join-Path $srcSources 'install.wim') 'INSTALL'; Set-Content (Join-Path $srcBoot 'bcd') 'BCD'
        $dst = Join-Path $d 'copy'
        try {
            Copy-MediaTreeLinked -Source $src -Destination $dst -CopyFiles @('sources\boot.wim')
            (Get-Content (Join-Path (Join-Path $dst 'sources') 'install.wim') -Raw).Trim() | Should -Be 'INSTALL'
            (Get-Content (Join-Path (Join-Path $dst 'boot') 'bcd') -Raw).Trim() | Should -Be 'BCD'
            Set-Content (Join-Path (Join-Path $dst 'sources') 'boot.wim') 'GEAENDERT'
            (Get-Content (Join-Path $srcSources 'boot.wim') -Raw).Trim() | Should -Be 'ORIGINAL'
        }
        finally { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It 'Auswertung der Image-Einstellungen: Soll/Ist-Vergleich, fehlende und abweichende Werte' {
        $exp = [pscustomobject]@{ registry = @([pscustomobject]@{ key = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection'; name = 'AllowTelemetry'; value = 1; source = 'telemetry.level' }, [pscustomobject]@{ key = 'HKLM:\SOFTWARE\X'; name = 'Y'; value = 0; source = 'privacy.z' }); powerSchemeGuid = '381b4222-f694-41f0-9685-ff5bb260df2e'; startMenuFiles = @('LayoutModification.json'); bitlockerPrepare = $true }
        $act = [pscustomobject]@{ Registry = @([pscustomobject]@{ key = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection'; name = 'AllowTelemetry'; exists = $true; value = 1 }, [pscustomobject]@{ key = 'HKLM:\SOFTWARE\X'; name = 'Y'; exists = $false; value = $null }); ActiveSchemeGuid = '8C5E7FDA-E8BF-4A96-9A85-A6E23A8C635C'; StartMenuFiles = @(); WinReEnabled = $false }
        $r = @(Get-SettingsChecks -Expected $exp -Actual $act)
        $r.Count | Should -Be 5
        @($r | Where-Object Result -eq 'PASS').Count | Should -Be 1
        ($r | Where-Object Check -like '*privacy.z*').Detail | Should -Be 'Wert fehlt'
        ($r | Where-Object Check -eq 'Energieschema aktiv').Result | Should -Be 'FAIL'
        $act2 = [pscustomobject]@{ Registry = @([pscustomobject]@{ key = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection'; name = 'AllowTelemetry'; exists = $true; value = '1' }, [pscustomobject]@{ key = 'HKLM:\SOFTWARE\X'; name = 'Y'; exists = $true; value = 0 }); ActiveSchemeGuid = '381B4222-F694-41F0-9685-FF5BB260DF2E'; StartMenuFiles = @('LayoutModification.json'); WinReEnabled = $true }
        Get-SmokeTestVerdict -Checks @(Get-SettingsChecks -Expected $exp -Actual $act2) | Should -Be 'Bestanden'
    }
    It 'Auswertung postsetup.status.json: Programme, Energie, fehlende Datei' {
        $st = [pscustomobject]@{ finished = '2026-01-01T00:00:00'; software = @([pscustomobject]@{ name = 'Beispiel-Agent'; status = 'installed'; exitCode = 0 }); power = [pscustomobject]@{ planned = 2; ok = 2; failed = 0 } }
        $exp = [pscustomobject]@{ powerCommands = 2 }
        $r = @(Get-PostSetupStatusChecks -Status $st -ManifestSoftware @([pscustomobject]@{ name = 'Beispiel-Agent' }) -ExpectedSettings $exp)
        Get-SmokeTestVerdict -Checks $r | Should -Be 'Bestanden'
        $st.software[0].status = 'failed'; $st.power.failed = 1
        $r2 = @(Get-PostSetupStatusChecks -Status $st -ManifestSoftware @([pscustomobject]@{ name = 'Beispiel-Agent' }) -ExpectedSettings $exp)
        @($r2 | Where-Object Result -eq 'FAIL').Count | Should -Be 2
        $r3 = @(Get-PostSetupStatusChecks -Status $null)
        $r3.Count | Should -Be 1; $r3[0].Result | Should -Be 'FAIL'
    }
    It 'Orchestrierung: ohne Hyper-V = Nicht ausgefuehrt mit Grund; mit Ergebnisdatei = Urteil; Fehler werfen nicht' {
        InModuleScope WinImager -Parameters @{ Root = $script:Root } {
            param($Root)
            $cfg = Get-WinImagerDefaultConfig; $cfg.safety.confirmationMode = 'type-word'; $cfg.account.passwordSource = 'prompt-at-install'
            $wd = Join-Path ([System.IO.Path]::GetTempPath()) ('sm-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $wd | Out-Null
            try {
                Mock Test-SmokeTestHost { [pscustomobject]@{ Available = $false; Reasons = @('kein Windows-Host') } }
                $r = Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Tools $null -Root $Root -WorkDir $wd
                $r.verdict | Should -Be 'Nicht ausgefuehrt'; $r.reason | Should -Match 'kein Windows-Host'
                Mock Test-SmokeTestHost { [pscustomobject]@{ Available = $true; Reasons = @() } }
                Mock Invoke-Native {
                    $i = $Arguments.IndexOf('-ResultPath'); $p = $Arguments[$i + 1].Trim('"')
                    ConvertTo-Json -InputObject @([pscustomobject]@{ Check = 'a'; Result = 'PASS'; Detail = '' }, [pscustomobject]@{ Check = 'b'; Result = 'FAIL'; Detail = 'x' }) | Set-Content -LiteralPath $p
                    [pscustomobject]@{ ExitCode = 1; Output = @() }
                }
                $r2 = Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Tools $null -Root $Root -WorkDir $wd -ExpectedBuild 26200
                $r2.verdict | Should -Be 'Durchgefallen'; @($r2.checks).Count | Should -Be 2; $r2.testIsoDerived | Should -BeFalse
                Mock Invoke-Native { [pscustomobject]@{ ExitCode = 1; Output = @('Hyper-V nicht verfuegbar') } }
                $r3 = Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Tools $null -Root $Root -WorkDir $wd
                $r3.verdict | Should -Be 'Nicht ausgefuehrt'; $r3.reason | Should -Match 'kein Ergebnis'
                Mock Invoke-Native { throw 'Absturz' }
                (Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Tools $null -Root $Root -WorkDir $wd).reason | Should -Match 'Absturz'
                # Produktiv-Konfiguration ohne Medienbaum: Test-ISO kann nicht abgeleitet werden
                $cfgP = Get-WinImagerDefaultConfig
                (Invoke-SmokeTest -Config $cfgP -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'weg') -Tools $null -Root $Root -WorkDir $wd).reason | Should -Match 'Medienbaum'
            }
            finally { Remove-Item -LiteralPath $wd -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    It 'Build und Test-HyperV sind gekoppelt (Schalter, Schritt, Exitcode 3, Ergebnisdatei) und der Test erzwingt nie einen Wipe-Bypass' {
        $b = Get-Content (Join-Path $script:Root 'Build-WinImagerIso.ps1') -Raw
        $b | Should -Match '\[switch\]\$SmokeTest'; $b | Should -Match '\[switch\]\$NoSmokeTest'; $b | Should -Match "Invoke-WinImagerStep 'Smoke-Test \(Hyper-V\)'"; $b | Should -Match 'Get-SmokeExitCode'
        $h = Get-Content (Join-Path $script:Root 'tests/Test-HyperV.ps1') -Raw
        $h | Should -Match '\[string\]\$ResultPath'; $h | Should -Match 'Get-SettingsChecks'; $h | Should -Match 'Get-PostSetupStatusChecks'
        (Get-Content (Join-Path $script:Root 'src/lib/SmokeTest.ps1') -Raw) | Should -Not -Match '(?i)confirmWipe|SkipConfirm'
    }
}

Describe 'Pruefbericht-Funde: Urteil, Hive-Aufraeumen, Validierung, Build-Reihenfolge' {
    It 'Fund 1: Exit 1 mit nur PASS-Pruefungen (abgebrochener Test) ist NIE Bestanden; leere Ergebnisdatei = Nicht ausgefuehrt mit Grund' {
        InModuleScope WinImager -Parameters @{ Root = $script:Root } {
            param($Root)
            $cfg = Get-WinImagerDefaultConfig; $cfg.safety.confirmationMode = 'type-word'; $cfg.account.passwordSource = 'prompt-at-install'
            $wd = Join-Path ([System.IO.Path]::GetTempPath()) ('sm1-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $wd | Out-Null
            try {
                Mock Test-SmokeTestHost { [pscustomobject]@{ Available = $true; Reasons = @() } }
                Mock Invoke-Native {
                    $i = $Arguments.IndexOf('-ResultPath'); $p = $Arguments[$i + 1].Trim('"')
                    ConvertTo-Json -InputObject @([pscustomobject]@{ Check = 'Installation abgeschlossen'; Result = 'PASS'; Detail = '' }) | Set-Content -LiteralPath $p
                    [pscustomobject]@{ ExitCode = 1; Output = @() }
                }
                $r = Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Root $Root -WorkDir $wd
                $r.verdict | Should -Be 'Durchgefallen'; $r.reason | Should -Match 'unvollstaendig'
                Mock Invoke-Native {
                    $i = $Arguments.IndexOf('-ResultPath'); $p = $Arguments[$i + 1].Trim('"')
                    '[]' | Set-Content -LiteralPath $p
                    [pscustomobject]@{ ExitCode = 1; Output = @('Hyper-V-Modul fehlt') }
                }
                $r2 = Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Root $Root -WorkDir $wd
                $r2.verdict | Should -Be 'Nicht ausgefuehrt'; $r2.reason | Should -Match 'keine Pruefungen.*Hyper-V-Modul fehlt'
                Mock Invoke-Native {
                    $i = $Arguments.IndexOf('-ResultPath'); $p = $Arguments[$i + 1].Trim('"')
                    ConvertTo-Json -InputObject @([pscustomobject]@{ Check = 'a'; Result = 'PASS'; Detail = '' }) | Set-Content -LiteralPath $p
                    [pscustomobject]@{ ExitCode = 0; Output = @() }
                }
                (Invoke-SmokeTest -Config $cfg -IsoPath (Join-Path $wd 'x.iso') -MediaDir (Join-Path $wd 'media') -Root $Root -WorkDir $wd).verdict | Should -Be 'Bestanden'
            }
            finally { Remove-Item -LiteralPath $wd -Recurse -Force -ErrorAction SilentlyContinue }
        }
        (Get-Content (Join-Path $script:Root 'tests/Test-HyperV.ps1') -Raw) | Should -Match "Add-Check 'Testlauf abgebrochen' [$]false"
    }
    It 'Fund 2: leere Software-Liste oder -SkipSoftwareChecks erzeugt keinen Scheincheck mit leerem Programmnamen' {
        $st = [pscustomobject]@{ finished = 'x'; software = @(); power = $null }
        foreach ($sw in @($null), @(), $null) {
            $r = @(Get-PostSetupStatusChecks -Status $st -ManifestSoftware $sw)
            $r.Count | Should -Be 1
            Get-SmokeTestVerdict -Checks $r | Should -Be 'Bestanden'
        }
    }
    It 'DWord-Werte: 0..4294967295 werden als vorzeichenbehafteter Int32 geschrieben; QWord/String/ExpandString unveraendert' {
        (ConvertTo-RegistryValue -Kind DWord -Value 1).Value | Should -Be 1
        (ConvertTo-RegistryValue -Kind DWord -Value 2147483647).Value | Should -Be 2147483647
        (ConvertTo-RegistryValue -Kind DWord -Value 2147483648).Value | Should -Be -2147483648
        (ConvertTo-RegistryValue -Kind DWord -Value 4294967295).Value | Should -Be -1
        (ConvertTo-RegistryValue -Kind QWord -Value '9000000000').Value | Should -BeOfType [long]
        (ConvertTo-RegistryValue -Kind String -Value 'x').Kind | Should -Be 'String'
        (ConvertTo-RegistryValue -Kind ExpandString -Value '%X%').Kind | Should -Be 'ExpandString'
    }
    It 'Fund 3: verwaiste TLR_*-Hives werden entladen; ein Entlade-Fehler laesst die uebrigen Hives nicht geladen' {
        $global:WinImagerHiveLog = New-Object System.Collections.ArrayList
        InModuleScope WinImager {
            Mock Invoke-Native { if ($Arguments[0] -eq 'query') { [pscustomobject]@{ ExitCode = $(if ("$Arguments" -match 'TLR_SYSTEM') { 0 } else { 1 }); Output = @() } } else { [pscustomobject]@{ ExitCode = 0; Output = @() } } }
            Mock Dismount-OfflineHive { [void]$global:WinImagerHiveLog.Add("unload $Name") }
            Clear-OfflineHives
        }
        @($global:WinImagerHiveLog) | Should -Be @('unload TLR_SYSTEM')
        $global:WinImagerHiveLog = New-Object System.Collections.ArrayList
        $mnt = Join-Path ([System.IO.Path]::GetTempPath()) ('mnt-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $mnt | Out-Null
        try {
            InModuleScope WinImager -Parameters @{ Mnt = $mnt } {
                param($Mnt)
                Mock Clear-OfflineHives { }
                Mock Mount-OfflineHive { }
                Mock Set-OfflineRegistryValue { }
                Mock Dismount-OfflineHive { [void]$global:WinImagerHiveLog.Add("unload $Name"); if ($Name -eq 'TLR_DEFAULT') { throw 'Zugriff verweigert' } }
                $plan = @([pscustomobject]@{ Hive = 'SOFTWARE'; Path = 'a'; Name = 'n'; Kind = 'DWord'; Value = 1; Source = 't' }, [pscustomobject]@{ Hive = 'DEFAULT'; Path = 'b'; Name = 'n'; Kind = 'DWord'; Value = 1; Source = 't' })
                { Invoke-OfflineRegistryPlan -MountDir $Mnt -Plan $plan } | Should -Throw '*blieben geladen*Zugriff verweigert*'
            }
        }
        finally { Remove-Item -LiteralPath $mnt -Recurse -Force -ErrorAction SilentlyContinue }
        @($global:WinImagerHiveLog) | Should -Be @('unload TLR_DEFAULT', 'unload TLR_SOFTWARE')
    }
    It 'Invoke-Native nimmt die Fehlerausgabe (stderr) in die Fehlermeldung auf' -Skip:([bool]$IsWindows) {
        InModuleScope WinImager {
            { Invoke-Native -FilePath 'sh' -Arguments @('-c', '"echo fehlertext >&2; exit 3"') -Activity 'Test' -NoLogOutput } | Should -Throw '*Exit 3*fehlertext*'
        }
    }
    It 'Fund 6: smokeTest.required braucht enabled; Hyper-V-Abhaengigkeiten werden vorab gemeldet' {
        $c = Get-WinImagerDefaultConfig; $c.smokeTest.required = $true
        (@(Test-WinImagerConfig -Config $c) -join "`n") | Should -Match 'smokeTest.required braucht smokeTest.enabled'
        $c.smokeTest.enabled = $true; $c.drivers.onNoMatch = 'abort'; $c.smokeTest.diskGB = 64; $c.disk.minDiskGb = 80
        $m = (@(Test-WinImagerConfig -Config $c) -join "`n")
        $m | Should -Match "onNoMatch 'abort'"; $m | Should -Match 'smokeTest.diskGB \(64\)'
        $c.drivers.onNoMatch = 'continue'; $c.disk.minDiskGb = 60
        @(Test-WinImagerConfig -Config $c).Count | Should -Be 0
    }
    It 'Fund 7: Schalter muessen echte Booleans sein; null-/falsche Abschnitte ergeben deutsche Meldungen statt Absturz' {
        $c = Get-WinImagerDefaultConfig; $c.settings.privacy.disableCopilot = 'false'
        (@(Test-WinImagerConfig -Config $c) -join "`n") | Should -Match 'settings.privacy.disableCopilot muss true oder false sein'
        $c2 = Get-WinImagerDefaultConfig; $c2.settings.edge = $null
        { @(Test-WinImagerConfig -Config $c2) } | Should -Not -Throw
        (@(Test-WinImagerConfig -Config $c2) -join "`n") | Should -Match 'settings.edge muss ein Objekt sein'
        $c3 = Get-WinImagerDefaultConfig; $c3.settings = 'x'
        (@(Test-WinImagerConfig -Config $c3) -join "`n") | Should -Match 'settings muss ein Objekt sein'
    }
    It 'Fund 12: Geheimnisse in Registry-Eintraegen und Token/Zugangsdaten in Edge-URLs werden abgelehnt' {
        $c = Get-WinImagerDefaultConfig
        $c.settings.registry = @([ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\WinImager'; name = 'ApiToken'; type = 'String'; value = 'abc' })
        (@(Test-WinImagerConfig -Config $c) -join "`n") | Should -Match 'Geheimnis'
        $c.settings.registry = @([ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\WinImager'; name = 'N'; type = 'String'; value = 'x'; extra = 1 }, [ordered]@{ hive = 'HKLM'; path = 'SOFTWARE\WinImager'; name = 'M'; type = 'String' })
        $m = (@(Test-WinImagerConfig -Config $c) -join "`n"); $m | Should -Match "unbekannter Schluessel 'extra'"; $m | Should -Match "Schluessel 'value' fehlt"
        $c.settings.registry = @(); $c.settings.edge.homepage = 'https://user:pw@intranet.example.com/?token=1'
        (@(Test-WinImagerConfig -Config $c) -join "`n") | Should -Match 'ohne Zugangsdaten oder Token'
        $c.settings.edge.homepage = 'https://intranet.example.com/start'
        @(Test-WinImagerConfig -Config $c).Count | Should -Be 0
    }
    It 'Standard-Apps: fehlender Anzeigename wird durch die ProgId ersetzt (ApplicationName nie leer)' {
        $x = [xml](New-DefaultAppAssociationsXml -Lines @('.pdf|AcroExch.Document.DC'))
        $x.DefaultAssociations.Association.ApplicationName | Should -Be 'AcroExch.Document.DC'
    }
    It 'Build: Schrittzahl stimmt, Einstellungen vor Payload und Commit, Smoke-Ergebnis wird im Smoke-Schritt festgehalten, Konflikte werden gemeldet' {
        $b = Get-Content (Join-Path $script:Root 'Build-WinImagerIso.ps1') -Raw
        $steps = [regex]::Matches($b, "Invoke-WinImagerStep '").Count
        $b | Should -Match "Start-WinImagerSteps -Total $steps\b"
        $names = @([regex]::Matches($b, "Invoke-WinImagerStep '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
        $iSet = [array]::IndexOf($names, 'Image-Einstellungen (Registry, Standard-Apps, Startmenue)')
        $iPay = [array]::IndexOf($names, 'Programme und SetupComplete ins Image'); $iCommit = [array]::IndexOf($names, 'Image speichern (Commit)')
        $iSmoke = [array]::IndexOf($names, 'Smoke-Test (Hyper-V)'); $iMf = [array]::IndexOf($names, 'Manifest schreiben')
        $iSet | Should -BeGreaterThan -1; $iSet | Should -BeLessThan $iPay; $iPay | Should -BeLessThan $iCommit
        $iMf | Should -BeLessThan $iSmoke
        $smokeBlock = $b.Substring($b.IndexOf("Invoke-WinImagerStep 'Smoke-Test (Hyper-V)'"), 1800)
        $smokeBlock | Should -Match 'Add-Member -NotePropertyName smokeTest'
        $b | Should -Match 'smokeTest.required ist aktiv, aber -NoSmokeTest'
        $b | Should -Match 'SmokeTestRequested'
    }
}

Describe 'Voraussetzungen: Layout-/Standard-Apps-Dateien'  {
    It 'prueft Existenz und Syntax (XML/JSON) ohne Inhalte zu melden' {
        $d = Join-Path ([System.IO.Path]::GetTempPath()) ('sf-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $d | Out-Null
        try {
            Set-Content (Join-Path $d 'ok.xml') '<a/>'; Set-Content (Join-Path $d 'bad.xml') '<a>'; Set-Content (Join-Path $d 'ok.json') '{"a":1}'; Set-Content (Join-Path $d 'bad.json') '{a'
            InModuleScope WinImager -Parameters @{ D = $d } {
                param($D)
                (Test-SettingsFile -Id 'x' -Name 'n' -Path (Join-Path $D 'ok.xml') -Kind Xml).Status | Should -Be 'OK'
                (Test-SettingsFile -Id 'x' -Name 'n' -Path (Join-Path $D 'bad.xml') -Kind Xml).Status | Should -Be 'Fail'
                (Test-SettingsFile -Id 'x' -Name 'n' -Path (Join-Path $D 'ok.json') -Kind Json).Status | Should -Be 'OK'
                (Test-SettingsFile -Id 'x' -Name 'n' -Path (Join-Path $D 'bad.json') -Kind Json).Status | Should -Be 'Fail'
                (Test-SettingsFile -Id 'x' -Name 'n' -Path (Join-Path $D 'fehlt.json') -Kind Json).Detail | Should -Match 'Fehlt'
            }
        }
        finally { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Describe 'GUI-Datenfluss ohne WPF (Konfiguration -> Oberflaeche -> Konfiguration)' {
    It 'leere und null-Eintraege bringen die Tabellenumwandlung nicht zu Fall (Regression: Start-Fehler)' {
        foreach ($grid in 'drivers', 'software', 'updates') {
            { ConvertTo-GridRows -Grid $grid -Items $null } | Should -Not -Throw
            { ConvertTo-GridRows -Grid $grid -Items @() } | Should -Not -Throw
            $r = ConvertTo-GridRows -Grid $grid -Items $null   # Zuweisung entpackt den Komma-Wrapper (wie foreach in der GUI)
            @($r).Count | Should -Be 0
            { ConvertFrom-GridRows -Grid $grid -Rows $null } | Should -Not -Throw
        }
    }
    It 'Defaults durchlaufen alle Felder und Tabellen wie Update-UiFromConfig/Get-ConfigFromUi (Round-Trip)' {
        $cfg = ConvertTo-HashtableDeep (Get-WinImagerDefaultConfig)
        $gridDefs = Get-GuiGridDefinitions
        # "UI" = Textwerte je Feld, wie sie die Controls halten
        $ui = @{}
        foreach ($p in Get-GuiPages) { foreach ($f in $p.Fields) { $ui[$f.Path] = ConvertTo-GuiText -Type $f.Type -Value (Get-ByPath -Object $cfg -Path $f.Path) } }
        $grids = @{}
        foreach ($g in $gridDefs.Keys) { $grids[$g] = ConvertTo-GridRows -Grid $g -Items (Get-ByPath -Object $cfg -Path $gridDefs[$g].ConfigPath) }
        # Rueckweg
        $out = ConvertTo-HashtableDeep $cfg
        foreach ($p in Get-GuiPages) { foreach ($f in $p.Fields) { Set-ByPath -Object $out -Path $f.Path -Value (ConvertFrom-GuiText -Type $f.Type -Value $ui[$f.Path]) } }
        foreach ($g in $gridDefs.Keys) { Set-ByPath -Object $out -Path $gridDefs[$g].ConfigPath -Value (ConvertFrom-GridRows -Grid $g -Rows $grids[$g]) }
        @(Test-WinImagerConfig -Config $out) | Should -BeNullOrEmpty
        $out.software.items[0].name | Should -Be 'Beispiel-Agent'
        @($out.features.enable).Count | Should -Be 0
        $out.drivers.essentialOnly | Should -BeTrue
        @($out.drivers.essentialClasses) | Should -Be @('SCSIAdapter', 'HDC', 'Net', 'System')
        $out.updates.catalog.osVersion | Should -Be $cfg.updates.catalog.osVersion
    }
    It 'mit Modellen und Programmen gefuellt: Round-Trip bleibt gueltig' {
        $cfg = ConvertTo-HashtableDeep (Get-WinImagerDefaultConfig)
        $cfg.drivers.models = @([ordered]@{ id = 'M1'; match = @('Model 1', '0AAA'); path = 'M1'; dellSystemId = '0AAA'; scope = 'essential' })
        $cfg.updates.items = @([ordered]@{ file = 'a.msu'; kind = 'LCU' })
        $rows = ConvertTo-GridRows -Grid drivers -Items $cfg.drivers.models
        $back = ConvertFrom-GridRows -Grid drivers -Rows $rows
        $back[0].dellSystemId | Should -Be '0AAA'; $back[0].scope | Should -Be 'essential'; @($back[0].match).Count | Should -Be 2
        $u = ConvertFrom-GridRows -Grid updates -Rows (ConvertTo-GridRows -Grid updates -Items $cfg.updates.items)
        $u[0].file | Should -Be 'a.msu'
    }
}

Describe 'GUI-Smoke-Test: echtes Gui.ps1 gegen WPF-Attrappen (nur ohne echtes WPF)' -Skip:([bool]('System.Windows.Window' -as [type]) -or -not (Get-Command pwsh -ErrorAction SilentlyContinue)) {
    BeforeAll {
        $script:Smoke = (& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'GuiHarness/Run-GuiSmoke.ps1') -Root $script:Root 2>&1 | Out-String) | ConvertFrom-Json
    }
    It 'Startpfad laeuft ohne Fehler durch (Regression: Null-Methodenaufruf in der Tabellenumwandlung)' {
        $script:Smoke.error | Should -BeNullOrEmpty
        $script:Smoke.started | Should -BeTrue
    }
    It 'alle Seiten, Navigation (inkl. Gruppen) und Tabellen sind aufgebaut' {
        $c = $script:Smoke.checks
        $c.pages | Should -Be 19; $c.panels | Should -Be 19; $c.navPageItems | Should -Be 19; $c.navHeaders | Should -Be 5
        $c.firstNav | Should -Be 'source'; $c.grids | Should -Be 'drivers,registry,software,updates'
    }
    It 'Defaults sind ueber die UI-Logik gueltig; Programm- und Treibertabelle laufen im Round-Trip' {
        $c = $script:Smoke.checks
        $c.defaultsValidErrors | Should -Be 0; $c.software0 | Should -Be 'Beispiel-Agent'; $c.essentialClasses | Should -Be 'SCSIAdapter,HDC,Net,System'
        $c.software | Should -Be 'Beispiel-Agent,7-Zip'; $c.driverModel | Should -Be '0CB5'; $c.cfg2Errors | Should -Be 0
        $c.reloadSoftwareRows | Should -Be 2; $c.reloadDriverRows | Should -Be 1; $c.afterNewSoftwareRows | Should -Be 1
    }
    It 'Klick auf "Konfiguration pruefen" meldet gueltig bzw. den Fehler; Seitenwechsel schaltet Panels' {
        $c = $script:Smoke.checks
        $c.checkOk | Should -Be 'Konfiguration ist gueltig.'; $c.checkBad | Should -Match 'languages.base'
        $c.appsVisible | Should -Be 'Visible'; $c.sourceCollapsed | Should -Be 'Collapsed'
    }
    It 'Apps-Checkliste und freie Namen landen in apps.remove' { $script:Smoke.checks.appsRemove | Should -Be 'Microsoft.BingNews,Eigene.App' }
    It 'Dunkel-Design: Brushes, gespeicherte Einstellung, kein Theme-Fehler; Dialoge bauen sich auf' {
        $c = $script:Smoke.checks
        $c.themeName | Should -Be 'Dark'; $c.windowBrush | Should -Be '#16181D'; $c.themeSaved | Should -Be 'Dark'
        $c.windowBgSet | Should -BeTrue; $c.themeError | Should -BeNullOrEmpty; $c.inventoryOk | Should -BeTrue
        # Brushes werden getauscht (nicht mutiert) und alle Zuordnungen neu gesetzt
        $c.windowBrushCurrent | Should -BeTrue; $c.resourceBrushCurrent | Should -BeTrue
        # Sprachauswahl-Dialog: Aufbau, Auswahl-Handler, Filter, Uebernahme (Basissprache wird aus den Zusatzsprachen entfernt)
        $c.langChoices | Should -BeGreaterThan 20; $c.langBaseItems | Should -Be $c.langChoices
        $c.langSelected | Should -Match 'fr-FR'; $c.langFiltered | Should -Be 3
        $c.langBase | Should -Be 'en-US'; $c.langAdditional | Should -Be 'de-DE,fr-FR'; $c.langKbd | Should -Be '0409:00000409'
        $c.langTz | Should -Be 'GMT Standard Time'; $c.langFods | Should -Be 'Basic,OCR'; $c.langErrors | Should -Be 0
    }
}
