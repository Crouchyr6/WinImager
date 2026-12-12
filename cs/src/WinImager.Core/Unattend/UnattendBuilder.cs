using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WinImager.Core;

/// <summary>Partitionsplan (EFI + MSR + Windows + Recovery).</summary>
public sealed record PartitionPlan(int EfiMb, int MsrMb, long WindowsMb, int RecoveryMb);

/// <summary>Zerlegte Join-Konto-Eingabe.</summary>
public sealed record JoinAccount(string Domain, string Username);

/// <summary>Unattend-Rendering. Eigenstaendig, ohne Abhaengigkeit zu Logging/Dism/Konfigurationspfaden.
/// Die Join-Zugangsdaten stehen nur in der kurzlebigen Laufzeit-Unattend im RAM der WinPE und werden nie protokolliert oder gespeichert.</summary>
public static class UnattendBuilder
{
    /// <summary>Generischer Installationsschluessel fuer Windows 11/10 Pro (kein Lizenzschluessel). Rueckfall fuer Laufzeitkonfigurationen
    /// ohne productKey.key (aeltere Medien); neue Builds legen den zur Edition passenden Schluessel ab (<see cref="WindowsEditions"/>).
    /// [pruefen] Aktivierung auf OEM-Geraeten ueber Firmware-Key auf echter Hardware verifizieren.</summary>
    public const string GenericProKey = WindowsEditions.GenericProKey;

    /// <summary>Die Unattend "verschleiert" Passwoerter nur: Base64(UTF-16LE(Passwort + Suffix)). KEIN Schutz. kind = Password | AdministratorPassword.</summary>
    public static string ToUnattendPassword(string plain, string kind = "Password")
    {
        if (kind != "Password" && kind != "AdministratorPassword") throw new ArgumentException("kind muss Password oder AdministratorPassword sein.", nameof(kind));
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(plain + kind));
    }

    /// <summary>Kryptografisch zufaelliges Passwort; ohne verwechselbare Zeichen; mind. je ein Zeichen jeder Klasse.</summary>
    public static string NewRandomPassword(int length = 20)
    {
        if (length < 12 || length > 64) throw new ArgumentOutOfRangeException(nameof(length), "Länge muss 12 bis 64 sein.");
        string[] sets = { "ABCDEFGHJKLMNPQRSTUVWXYZ", "abcdefghijkmnopqrstuvwxyz", "23456789", "!#$%&*+-=?@" };
        var all = string.Concat(sets);
        static char Pick(string chars) => chars[RandomNumberGenerator.GetInt32(chars.Length)];
        var chars = new List<char>();
        foreach (var s in sets) chars.Add(Pick(s));
        while (chars.Count < length) chars.Add(Pick(all));
        for (int i = chars.Count - 1; i > 0; i--)   // Fisher-Yates
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars.ToArray());
    }

    /// <summary>Mind. 8 Zeichen und mind. 3 von 4 Zeichenklassen. Passwort existiert nur kurz im Speicher, wird nie gespeichert oder protokolliert.</summary>
    public static bool TestPasswordComplexity(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8) return false;
        int classes = 0;
        if (Regex.IsMatch(password, "[A-Z]")) classes++;
        if (Regex.IsMatch(password, "[a-z]")) classes++;
        if (Regex.IsMatch(password, @"\d")) classes++;
        if (Regex.IsMatch(password, "[^A-Za-z0-9]")) classes++;
        return classes >= 3;
    }

    /// <summary>EFI + MSR + Windows (fix) + Recovery (Rest). Windows-Groesse = Platte - Rest - 4 MB Reserve.</summary>
    public static PartitionPlan GetPartitionPlanMb(long diskSizeMb, int efiMb = 260, int recoveryMb = 1000, int msrMb = 16)
    {
        long win = diskSizeMb - efiMb - msrMb - recoveryMb - 4;
        if (win < 20000) throw new InvalidOperationException($"Platte zu klein ({diskSizeMb} MB): Windows-Partition wäre nur {win} MB.");
        return new PartitionPlan(efiMb, msrMb, win, recoveryMb);
    }

    public static string ToXmlText(string? text) => SecurityElement.Escape(text ?? "") ?? "";

    /// <summary>generic (frueher generic-pro): der beim Build zur Edition ermittelte Schluessel; ohne Schluessel der Pro-Schluessel (alte Medien).
    /// none oder leer: kein Schluessel.</summary>
    public static string NewProductKeyBlock(string? mode, string? key = null)
    {
        if (!WindowsEditions.UsesGenericKey(mode)) return "";
        var k = string.IsNullOrWhiteSpace(key) ? GenericProKey : key.Trim().ToUpperInvariant();
        if (!WindowsEditions.IsProductKeyFormat(k)) throw new InvalidOperationException("Ungültiger Produktschlüssel in der Laufzeitkonfiguration.");
        return $"<ProductKey><Key>{k}</Key><WillShowUI>OnError</WillShowUI></ProductKey>";
    }

    /// <summary>Sprache der Setup-Oberflaeche (muss in der boot.wim vorhanden sein): languages.setupUi, sonst die Basissprache (alte Medien).</summary>
    public static string GetSetupUiLanguage(WinImagerConfig runtime)
    {
        var s = Jx.Str(runtime, "languages.setupUi");
        return s.Length > 0 ? s : Jx.Str(runtime, "languages.base");
    }

    /// <summary>Offline-Treiberinjektion (offlineServicing) von einem Pfad auf dem Installationsmedium.</summary>
    public static string NewDriverBlock(string? driverPath)
    {
        if (string.IsNullOrEmpty(driverPath)) return "";
        var p = ToXmlText(driverPath);
        return $"""
<settings pass="offlineServicing">
    <component name="Microsoft-Windows-PnpCustomizationsNonWinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <DriverPaths>
        <PathAndCredentials wcm:action="add" wcm:keyValue="1"><Path>{p}</Path></PathAndCredentials>
      </DriverPaths>
    </component>
  </settings>
""";
    }

    /// <summary>Zerlegt die Eingabe des Technikers ("user", "DOMAIN\user" oder "user@domain") in Domaene und Benutzername.
    /// Ohne Domaenenangabe gilt defaultDomain. Leere/unbrauchbare Eingabe: null.</summary>
    public static JoinAccount? ToJoinAccount(string? input, string defaultDomain)
    {
        var t = (input ?? "").Trim();
        if (t.Length == 0) return null;
        var domain = defaultDomain; var user = t;
        if (t.Contains('\\')) { int i = t.IndexOf('\\'); domain = t[..i]; user = t[(i + 1)..]; }
        else if (t.Contains('@')) { int i = t.LastIndexOf('@'); user = t[..i]; domain = t[(i + 1)..]; }
        if (user.Trim().Length == 0 || domain.Trim().Length == 0) return null;
        return new JoinAccount(domain.Trim(), user.Trim());
    }

    /// <summary>Computername aus Praefix + Seriennummer: nur A-Z, 0-9, -; max. 15 Zeichen (bei Platzmangel zaehlt das Ende der Seriennummer);
    /// nicht nur Ziffern. Platzhalter-Seriennummern der Hersteller ("To Be Filled By O.E.M." u. a.) ergeben "" (dann vergibt Windows den Namen).</summary>
    public static string GetComputerNameFromSerial(string? serial, string? prefix = "")
    {
        var s = Regex.Replace(serial ?? "", "[^A-Za-z0-9]", "").ToUpperInvariant();
        var p = Regex.Replace(prefix ?? "", "[^A-Za-z0-9-]", "").ToUpperInvariant();
        if (s.Length == 0 || Regex.IsMatch(s, "^(TOBEFILLED.*|DEFAULTSTRING|NONE|NOTSPECIFIED|SYSTEMSERIAL.*|NA|0+)$", RegexOptions.IgnoreCase)) return "";
        int room = 15 - p.Length;
        if (room < 1) return "";
        if (s.Length > room) s = s[^room..];
        var name = p + s;
        if (Regex.IsMatch(name, @"^\d+$") || name.StartsWith('-') || name.EndsWith('-')) return "";
        return name;
    }

    /// <summary>&lt;ComputerName&gt; fuer den specialize-Pass (leer = Windows vergibt den Namen).</summary>
    public static string NewComputerNameBlock(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        if (!Regex.IsMatch(name, "^[A-Za-z0-9-]{1,15}$", RegexOptions.IgnoreCase)) throw new ArgumentException($"Ungültiger Computername: '{name}'.", nameof(name));
        return $"<ComputerName>{name}</ComputerName>";
    }

    /// <summary>Komponente Microsoft-Windows-UnattendedJoin (specialize): tritt der Domaene mit dem Konto des Technikers bei.
    /// Ohne Domaene, Konto oder Kennwort: "" (kein Join). Alle Werte werden XML-escaped. Das Kennwort steht nur in der kurzlebigen Laufzeit-Unattend (RAM der WinPE).</summary>
    public static string NewDomainJoinBlock(string? domain, string? ou, string? credentialDomain, string? username, string? plainPassword)
    {
        if (string.IsNullOrEmpty(domain) || string.IsNullOrEmpty(username) || string.IsNullOrEmpty(plainPassword)) return "";
        var cd = string.IsNullOrEmpty(credentialDomain) ? domain : credentialDomain;
        var ouXml = string.IsNullOrEmpty(ou) ? "" : $"<MachineObjectOU>{ToXmlText(ou)}</MachineObjectOU>";
        return $"""
<component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <Identification>
        <Credentials>
          <Domain>{ToXmlText(cd)}</Domain>
          <Username>{ToXmlText(username)}</Username>
          <Password>{ToXmlText(plainPassword)}</Password>
        </Credentials>
        <JoinDomain>{ToXmlText(domain)}</JoinDomain>
        {ouXml}
      </Identification>
    </component>
""";
    }

    /// <summary>Ersetzt {{NAME}}-Platzhalter. Werte werden XML-escaped, ausser Schluessel auf _BLOCK (fertiges XML).
    /// Bricht ab, wenn ein Platzhalter ohne Wert bleibt, und prueft das Ergebnis auf gueltiges XML.</summary>
    public static string ResolveTemplate(string template, IReadOnlyDictionary<string, string> values)
    {
        var o = template;
        foreach (var (k, raw) in values)
        {
            var v = raw ?? "";
            if (!k.EndsWith("_BLOCK", StringComparison.OrdinalIgnoreCase)) v = ToXmlText(v);
            o = o.Replace("{{" + k + "}}", v);
        }
        var left = Regex.Matches(o, @"\{\{[A-Z0-9_]+\}\}").Select(m => m.Value).Distinct().ToList();
        if (left.Count > 0) throw new InvalidOperationException("Unaufgelöste Platzhalter in der Unattend: " + string.Join(", ", left));
        new XmlDocument().LoadXml(o);   // wirft bei ungueltigem XML
        return o;
    }

    /// <summary>Baut die Platzhalterwerte aus der Laufzeitkonfiguration (runtime.json) + Entscheidungen des Wrappers.
    /// Das Klartextpasswort wird nur hier verschleiert und nirgends protokolliert.</summary>
    public static Dictionary<string, string> GetValues(WinImagerConfig runtime, int diskNumber, long diskSizeMb, string plainPassword,
        string driverPath = "", string computerName = "", string joinDomain = "", string joinUser = "", string joinPlainPassword = "")
    {
        var plan = GetPartitionPlanMb(diskSizeMb, runtime.Int("disk.efiMb"), runtime.Int("disk.recoveryMb"));
        var lc = Jx.Str(runtime, "languages.base");
        static string B(bool x) => x ? "true" : "false";
        // Domaenen-Join nur, wenn im Medium aktiviert UND der Techniker Konto + Kennwort eingegeben hat (sonst manueller Join).
        var join = "";
        if (runtime.Bool("domainJoin.enabled") && joinUser.Length > 0 && joinPlainPassword.Length > 0)
            join = NewDomainJoinBlock(Jx.Str(runtime, "domainJoin.name"), Jx.Str(runtime, "domainJoin.ou"), joinDomain, joinUser, joinPlainPassword);
        var pw = ToUnattendPassword(plainPassword, "Password");
        return new Dictionary<string, string>
        {
            ["DISK_ID"] = diskNumber.ToString(CultureInfo.InvariantCulture),
            ["EFI_MB"] = plan.EfiMb.ToString(CultureInfo.InvariantCulture),
            ["MSR_MB"] = plan.MsrMb.ToString(CultureInfo.InvariantCulture),
            ["WINDOWS_MB"] = plan.WindowsMb.ToString(CultureInfo.InvariantCulture),
            ["RECOVERY_MB"] = plan.RecoveryMb.ToString(CultureInfo.InvariantCulture),
            ["UI_LANGUAGE"] = lc,
            ["SETUP_UI_LANGUAGE"] = GetSetupUiLanguage(runtime),
            ["INPUT_LOCALE"] = Jx.Str(runtime, "languages.inputLocale"),
            ["TIME_ZONE"] = Jx.Str(runtime, "languages.timeZone"),
            ["ACCOUNT_NAME"] = Jx.Str(runtime, "account.name"),
            ["PASSWORD_B64"] = pw,
            ["LOGON_COUNT"] = runtime.Int("account.autoLogonCount").ToString(CultureInfo.InvariantCulture),
            ["HIDE_EULA"] = B(runtime.Bool("oobe.hideEula")),
            ["HIDE_NETWORK"] = B(runtime.Bool("oobe.hideNetwork")),
            ["HIDE_ACCOUNT"] = B(runtime.Bool("oobe.hideAccount")),
            ["PROTECT_YOUR_PC"] = runtime.Bool("oobe.hidePrivacy") ? "3" : "1",
            ["PRODUCTKEY_BLOCK"] = NewProductKeyBlock(Jx.Str(runtime, "productKey.mode"), Jx.Str(runtime, "productKey.key")),
            ["DRIVER_BLOCK"] = NewDriverBlock(driverPath),
            ["COMPUTERNAME_BLOCK"] = NewComputerNameBlock(computerName),
            ["JOIN_BLOCK"] = join,
            ["AUTOLOGON_DOMAIN_BLOCK"] = join.Length > 0 ? "<Domain>.</Domain>" : "",   // lokales Konto auf einem beigetretenen Geraet ('.' = dieser Computer) [unverifiziert]
        };
    }

    /// <summary>Komplett: Vorlage laden, Werte bilden, rendern. templateXml = null laedt LoadTemplate(projectRoot).</summary>
    public static string Render(WinImagerConfig runtime, int diskNumber, long diskSizeMb, string plainPassword, string driverPath = "",
        string computerName = "", string joinDomain = "", string joinUser = "", string joinPlainPassword = "", string? templateXml = null, string? projectRoot = null)
    {
        var tpl = templateXml ?? LoadTemplate(projectRoot);
        return ResolveTemplate(tpl, GetValues(runtime, diskNumber, diskSizeMb, plainPassword, driverPath, computerName, joinDomain, joinUser, joinPlainPassword));
    }

    /// <summary>Relativer Pfad der Vorlage unterhalb der Projektwurzel.</summary>
    public static readonly string TemplateRelativePath = Path.Combine("src", "templates", "unattend.template.xml");

    /// <summary>Laedt die Vorlage zur Laufzeit aus projectRoot/src/templates (falls vorhanden), sonst die eingebettete Kopie.</summary>
    public static string LoadTemplate(string? projectRoot = null)
    {
        if (!string.IsNullOrEmpty(projectRoot))
        {
            var p = Path.Combine(projectRoot, TemplateRelativePath);
            if (File.Exists(p)) return File.ReadAllText(p, Encoding.UTF8);
        }
        return EmbeddedTemplate;
    }

    /// <summary>Eingebettete Kopie von src/templates/unattend.template.xml (ein Test stellt sicher, dass sie mit der Datei uebereinstimmt).</summary>
    public const string EmbeddedTemplate = """
<?xml version="1.0" encoding="utf-8"?>
<!--
  WinImager Windows 11 - Unattend-VORLAGE (kein autounattend.xml!)
  Platzhalter {{...}} werden zur Laufzeit vom WinPE-Wrapper ersetzt (Zielplatte, Passwort, Treiberpfad,
  optional Computername und Domaenen-Join; die Join-Zugangsdaten stehen NUR in der Laufzeit-Datei im RAM der WinPE).
  Diese Datei wird absichtlich NICHT als autounattend.xml ins ISO-Root gelegt, weil Setup sonst
  ohne Wrapper (ohne Sicherheitsabfrage, mit fester DiskID) die Platte loeschen koennte.
-->
<unattend xmlns="urn:schemas-microsoft-com:unattend">
  <settings pass="windowsPE">
    <component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <SetupUILanguage>
        <UILanguage>{{SETUP_UI_LANGUAGE}}</UILanguage>
      </SetupUILanguage>
      <InputLocale>{{INPUT_LOCALE}}</InputLocale>
      <SystemLocale>{{UI_LANGUAGE}}</SystemLocale>
      <UILanguage>{{UI_LANGUAGE}}</UILanguage>
      <UserLocale>{{UI_LANGUAGE}}</UserLocale>
    </component>
    <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <DiskConfiguration>
        <Disk wcm:action="add">
          <DiskID>{{DISK_ID}}</DiskID>
          <WillWipeDisk>true</WillWipeDisk>
          <CreatePartitions>
            <CreatePartition wcm:action="add"><Order>1</Order><Type>EFI</Type><Size>{{EFI_MB}}</Size></CreatePartition>
            <CreatePartition wcm:action="add"><Order>2</Order><Type>MSR</Type><Size>{{MSR_MB}}</Size></CreatePartition>
            <CreatePartition wcm:action="add"><Order>3</Order><Type>Primary</Type><Size>{{WINDOWS_MB}}</Size></CreatePartition>
            <CreatePartition wcm:action="add"><Order>4</Order><Type>Primary</Type><Extend>true</Extend></CreatePartition>
          </CreatePartitions>
          <ModifyPartitions>
            <ModifyPartition wcm:action="add"><Order>1</Order><PartitionID>1</PartitionID><Format>FAT32</Format><Label>System</Label></ModifyPartition>
            <ModifyPartition wcm:action="add"><Order>2</Order><PartitionID>2</PartitionID></ModifyPartition>
            <ModifyPartition wcm:action="add"><Order>3</Order><PartitionID>3</PartitionID><Format>NTFS</Format><Label>Windows</Label><Letter>C</Letter></ModifyPartition>
            <ModifyPartition wcm:action="add"><Order>4</Order><PartitionID>4</PartitionID><Format>NTFS</Format><Label>Recovery</Label><TypeID>DE94BBA4-06D1-4D40-A16A-BFD50179D6AC</TypeID></ModifyPartition>
          </ModifyPartitions>
        </Disk>
        <WillShowUI>OnError</WillShowUI>
      </DiskConfiguration>
      <ImageInstall>
        <OSImage>
          <InstallTo>
            <DiskID>{{DISK_ID}}</DiskID>
            <PartitionID>3</PartitionID>
          </InstallTo>
          <WillShowUI>OnError</WillShowUI>
        </OSImage>
      </ImageInstall>
      <UserData>
        {{PRODUCTKEY_BLOCK}}
        <AcceptEula>true</AcceptEula>
      </UserData>
    </component>
  </settings>
  {{DRIVER_BLOCK}}
  <settings pass="specialize">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      {{COMPUTERNAME_BLOCK}}
      <TimeZone>{{TIME_ZONE}}</TimeZone>
    </component>
    {{JOIN_BLOCK}}
  </settings>
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-International-Core" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <InputLocale>{{INPUT_LOCALE}}</InputLocale>
      <SystemLocale>{{UI_LANGUAGE}}</SystemLocale>
      <UILanguage>{{UI_LANGUAGE}}</UILanguage>
      <UserLocale>{{UI_LANGUAGE}}</UserLocale>
    </component>
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <OOBE>
        <HideEULAPage>{{HIDE_EULA}}</HideEULAPage>
        <HideLocalAccountScreen>{{HIDE_ACCOUNT}}</HideLocalAccountScreen>
        <HideOnlineAccountScreens>{{HIDE_ACCOUNT}}</HideOnlineAccountScreens>
        <HideWirelessSetupInOOBE>{{HIDE_NETWORK}}</HideWirelessSetupInOOBE>
        <NetworkLocation>Work</NetworkLocation>
        <ProtectYourPC>{{PROTECT_YOUR_PC}}</ProtectYourPC>
      </OOBE>
      <UserAccounts>
        <LocalAccounts>
          <LocalAccount wcm:action="add">
            <Name>{{ACCOUNT_NAME}}</Name>
            <DisplayName>{{ACCOUNT_NAME}}</DisplayName>
            <Group>Administrators</Group>
            <Password>
              <Value>{{PASSWORD_B64}}</Value>
              <PlainText>false</PlainText>
            </Password>
          </LocalAccount>
        </LocalAccounts>
      </UserAccounts>
      <AutoLogon>
        <Enabled>true</Enabled>
        <LogonCount>{{LOGON_COUNT}}</LogonCount>
        <Username>{{ACCOUNT_NAME}}</Username>
        {{AUTOLOGON_DOMAIN_BLOCK}}
        <Password>
          <Value>{{PASSWORD_B64}}</Value>
          <PlainText>false</PlainText>
        </Password>
      </AutoLogon>
      <!-- Rueckfallweg: Windows ueberspringt SetupComplete.cmd bei OEM-Produktschluesseln (ausser Enterprise).
           Das Skript laeuft dann bei der ersten Anmeldung des temporaeren Kontos; eine Erledigt-Marke verhindert den doppelten Lauf. -->
      <FirstLogonCommands>
        <SynchronousCommand wcm:action="add">
          <Order>1</Order>
          <Description>WinImager Nachinstallation (falls SetupComplete.cmd nicht lief)</Description>
          <CommandLine>cmd.exe /c powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%SystemRoot%\Setup\Scripts\Invoke-WinImagerPostSetup.ps1" -Trigger FirstLogon</CommandLine>
        </SynchronousCommand>
      </FirstLogonCommands>
    </component>
  </settings>
</unattend>
""";
}
