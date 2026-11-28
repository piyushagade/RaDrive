namespace RaDrive.Services;

/// <summary>
/// Lightweight multi-language localization service supporting 8 UI languages with instant switching.
/// </summary>
public static class LocalizationService
{
    public static readonly IReadOnlyList<(string Code, string DisplayName)> SupportedLanguages =
    [
        ("en", "English"),
        ("es", "Español"),
        ("fr", "Français"),
        ("de", "Deutsch"),
        ("ja", "日本語"),
        ("ko", "한국어"),
        ("zh", "中文 (简体)"),
        ("hi", "हिन्दी")
    ];

    public static string CurrentLanguage { get; private set; } = "en";

    public static event EventHandler? LanguageChanged;

    public static void SetLanguage(string code)
    {
        var normalized = SupportedLanguages.Any(l => l.Code == code) ? code : "en";
        if (CurrentLanguage == normalized) return;
        CurrentLanguage = normalized;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string T(string key)
    {
        if (Strings.TryGetValue(CurrentLanguage, out var map) && map.TryGetValue(key, out var val))
            return val;
        if (Strings["en"].TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = new()
    {
        ["en"] = new()
        {
            ["Nav.Dashboard"] = "Dashboard",
            ["Nav.Activity"] = "Activity",
            ["Nav.Providers"] = "Providers",
            ["Nav.WhatsNew"] = "What's New",
            ["Nav.About"] = "About",
            ["Nav.Settings"] = "Settings",
            ["Dashboard.Title"] = "Dashboard",
            ["Dashboard.Subtitle"] = "Mount cloud storage, S3 buckets, NAS shares, and local folders as native Windows drive letters.",
            ["Dashboard.AddDrive"] = "Add Drive",
            ["Dashboard.MountAll"] = "Mount All",
            ["Dashboard.UnmountAll"] = "Unmount All",
            ["Dashboard.ConfiguredDrives"] = "Configured Drives",
            ["Activity.Title"] = "Activity & File Locks",
            ["Providers.Title"] = "Storage Providers",
            ["Settings.Title"] = "Settings",
            ["Settings.Save"] = "Save Settings",
            ["Common.Mount"] = "Mount",
            ["Common.Unmount"] = "Unmount"
        },
        ["es"] = new()
        {
            ["Nav.Dashboard"] = "Panel",
            ["Nav.Activity"] = "Actividad",
            ["Nav.Providers"] = "Proveedores",
            ["Nav.WhatsNew"] = "Novedades",
            ["Nav.About"] = "Acerca de",
            ["Nav.Settings"] = "Configuración",
            ["Dashboard.Title"] = "Panel",
            ["Dashboard.Subtitle"] = "Monta almacenamiento en la nube, buckets S3, NAS y carpetas locales como unidades de Windows.",
            ["Dashboard.AddDrive"] = "Añadir unidad",
            ["Dashboard.MountAll"] = "Montar todo",
            ["Dashboard.UnmountAll"] = "Desmontar todo",
            ["Dashboard.ConfiguredDrives"] = "Unidades configuradas",
            ["Activity.Title"] = "Actividad y bloqueos",
            ["Providers.Title"] = "Proveedores de almacenamiento",
            ["Settings.Title"] = "Configuración",
            ["Settings.Save"] = "Guardar cambios",
            ["Common.Mount"] = "Montar",
            ["Common.Unmount"] = "Desmontar"
        },
        ["fr"] = new()
        {
            ["Nav.Dashboard"] = "Tableau de bord",
            ["Nav.Activity"] = "Activité",
            ["Nav.Providers"] = "Fournisseurs",
            ["Nav.WhatsNew"] = "Nouveautés",
            ["Nav.About"] = "À propos",
            ["Nav.Settings"] = "Paramètres",
            ["Dashboard.Title"] = "Tableau de bord",
            ["Dashboard.Subtitle"] = "Montez vos stockages cloud, buckets S3, NAS et dossiers locaux en lecteurs Windows natifs.",
            ["Dashboard.AddDrive"] = "Ajouter un lecteur",
            ["Dashboard.MountAll"] = "Tout monter",
            ["Dashboard.UnmountAll"] = "Tout démonter",
            ["Dashboard.ConfiguredDrives"] = "Lecteurs configurés",
            ["Activity.Title"] = "Activité et verrous",
            ["Providers.Title"] = "Fournisseurs de stockage",
            ["Settings.Title"] = "Paramètres",
            ["Settings.Save"] = "Enregistrer",
            ["Common.Mount"] = "Monter",
            ["Common.Unmount"] = "Démonter"
        },
        ["de"] = new()
        {
            ["Nav.Dashboard"] = "Übersicht",
            ["Nav.Activity"] = "Aktivität",
            ["Nav.Providers"] = "Anbieter",
            ["Nav.WhatsNew"] = "Neuigkeiten",
            ["Nav.About"] = "Über",
            ["Nav.Settings"] = "Einstellungen",
            ["Dashboard.Title"] = "Übersicht",
            ["Dashboard.Subtitle"] = "Cloud-Speicher, S3-Buckets, NAS-Freigaben und lokale Ordner als Windows-Laufwerke einbinden.",
            ["Dashboard.AddDrive"] = "Laufwerk hinzufügen",
            ["Dashboard.MountAll"] = "Alle einbinden",
            ["Dashboard.UnmountAll"] = "Alle trennen",
            ["Dashboard.ConfiguredDrives"] = "Konfigurierte Laufwerke",
            ["Activity.Title"] = "Aktivität & Dateisperren",
            ["Providers.Title"] = "Speicheranbieter",
            ["Settings.Title"] = "Einstellungen",
            ["Settings.Save"] = "Speichern",
            ["Common.Mount"] = "Einbinden",
            ["Common.Unmount"] = "Trennen"
        },
        ["ja"] = new()
        {
            ["Nav.Dashboard"] = "ダッシュボード",
            ["Nav.Activity"] = "アクティビティ",
            ["Nav.Providers"] = "プロバイダー",
            ["Nav.WhatsNew"] = "新機能",
            ["Nav.About"] = "バージョン情報",
            ["Nav.Settings"] = "設定",
            ["Dashboard.Title"] = "ダッシュボード",
            ["Dashboard.Subtitle"] = "クラウドストレージ、S3、NAS、ローカルフォルダをWindowsドライブとしてマウントします。",
            ["Dashboard.AddDrive"] = "ドライブを追加",
            ["Dashboard.MountAll"] = "すべてマウント",
            ["Dashboard.UnmountAll"] = "すべて切断",
            ["Dashboard.ConfiguredDrives"] = "設定済みドライブ",
            ["Activity.Title"] = "アクティビティとロック",
            ["Providers.Title"] = "ストレージプロバイダー",
            ["Settings.Title"] = "設定",
            ["Settings.Save"] = "設定を保存",
            ["Common.Mount"] = "マウント",
            ["Common.Unmount"] = "切断"
        },
        ["ko"] = new()
        {
            ["Nav.Dashboard"] = "대시보드",
            ["Nav.Activity"] = "활동",
            ["Nav.Providers"] = "공급자",
            ["Nav.WhatsNew"] = "새로운 기능",
            ["Nav.About"] = "정보",
            ["Nav.Settings"] = "설정",
            ["Dashboard.Title"] = "대시보드",
            ["Dashboard.Subtitle"] = "클라우드 스토리지, S3 버킷, NAS 및 로컬 폴더를 Windows 드라이브로 마운트합니다.",
            ["Dashboard.AddDrive"] = "드라이브 추가",
            ["Dashboard.MountAll"] = "모두 마운트",
            ["Dashboard.UnmountAll"] = "모두 해제",
            ["Dashboard.ConfiguredDrives"] = "구성된 드라이브",
            ["Activity.Title"] = "활동 및 파일 잠금",
            ["Providers.Title"] = "스토리지 공급자",
            ["Settings.Title"] = "설정",
            ["Settings.Save"] = "설정 저장",
            ["Common.Mount"] = "마운트",
            ["Common.Unmount"] = "해제"
        },
        ["zh"] = new()
        {
            ["Nav.Dashboard"] = "仪表盘",
            ["Nav.Activity"] = "活动",
            ["Nav.Providers"] = "存储服务",
            ["Nav.WhatsNew"] = "更新日志",
            ["Nav.About"] = "关于",
            ["Nav.Settings"] = "设置",
            ["Dashboard.Title"] = "仪表盘",
            ["Dashboard.Subtitle"] = "将云盘、S3 对象存储、NAS 和本地目录挂载为 Windows 本地驱动器。",
            ["Dashboard.AddDrive"] = "添加驱动器",
            ["Dashboard.MountAll"] = "全部挂载",
            ["Dashboard.UnmountAll"] = "全部卸载",
            ["Dashboard.ConfiguredDrives"] = "已配置的驱动器",
            ["Activity.Title"] = "活动与文件锁",
            ["Providers.Title"] = "存储服务提供商",
            ["Settings.Title"] = "设置",
            ["Settings.Save"] = "保存设置",
            ["Common.Mount"] = "挂载",
            ["Common.Unmount"] = "卸载"
        },
        ["hi"] = new()
        {
            ["Nav.Dashboard"] = "डैशबोर्ड",
            ["Nav.Activity"] = "गतिविधि",
            ["Nav.Providers"] = "प्रदाता",
            ["Nav.WhatsNew"] = "नया क्या है",
            ["Nav.About"] = "परिचय",
            ["Nav.Settings"] = "सेटिंग्स",
            ["Dashboard.Title"] = "डैशबोर्ड",
            ["Dashboard.Subtitle"] = "क्लाउड स्टोरेज, S3, NAS और लोकल फ़ोल्डर को Windows ड्राइव के रूप में माउंट करें।",
            ["Dashboard.AddDrive"] = "ड्राइव जोड़ें",
            ["Dashboard.MountAll"] = "सभी माउंट करें",
            ["Dashboard.UnmountAll"] = "सभी अनमाउंट करें",
            ["Dashboard.ConfiguredDrives"] = "कॉन्फ़िगर की गई ड्राइव",
            ["Activity.Title"] = "गतिविधि और फ़ाइल लॉक",
            ["Providers.Title"] = "स्टोरेज प्रदाता",
            ["Settings.Title"] = "सेटिंग्स",
            ["Settings.Save"] = "सेटिंग्स सहेजें",
            ["Common.Mount"] = "माउंट",
            ["Common.Unmount"] = "अनमाउंट"
        }
    };
}
