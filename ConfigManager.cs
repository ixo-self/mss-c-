using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AbyssCore
{
    /// <summary>
    /// 設定檔管理器 (支援 config.json 與 texts.json 動態載入，包含資源路徑、命名規則、訊息模版與管線工作流)
    /// </summary>
    public static class ConfigManager
    {
        public static BotConfig Config { get; private set; } = new();
        public static TextsConfig Texts { get; private set; } = new();
        public static string BasePath { get; private set; } = "";

        /// <summary>
        /// 取得 10 組喵喵病毒專屬 GIF 媒體連結 (優先讀取 texts.json 設定，不足 10 組自動補齊內建高速連結)
        /// </summary>
        public static List<string> GetNekoGifs()
        {
            var list = new List<string>(Texts.NekoVirus.Gifs);
            int idx = 0;
            while (list.Count < 10 && idx < AssetConstants.DefaultNekoVirusGifs.Length)
            {
                list.Add(AssetConstants.DefaultNekoVirusGifs[idx++]);
            }
            return list;
        }

        public static void Load(string basePath)
        {
            BasePath = basePath;
            string configPath = Path.Combine(basePath, "config.json");
            if (File.Exists(configPath))
            {
                try
                {
                    string json = File.ReadAllText(configPath);
                    Config = JsonSerializer.Deserialize<BotConfig>(json) ?? new();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[!] 讀取 config.json 失敗: {ex.Message}");
                }
            }

            string textsPath = Path.Combine(basePath, "texts.json");
            string examplePath = Path.Combine(basePath, "texts.example.json");

            // 若 texts.json 不存在但 texts.example.json 存在，自動複製建立預設檔供用戶自訂
            if (!File.Exists(textsPath) && File.Exists(examplePath))
            {
                try
                {
                    File.Copy(examplePath, textsPath, overwrite: false);
                    Console.WriteLine("[✦] texts.json 不存在，已自動根據 texts.example.json 初始化新設定檔。");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[!] 初始化 texts.json 失敗: {ex.Message}");
                }
            }

            if (File.Exists(textsPath))
            {
                try
                {
                    string json = File.ReadAllText(textsPath);
                    Texts = JsonSerializer.Deserialize<TextsConfig>(json) ?? new();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[!] 讀取 texts.json 失敗: {ex.Message}");
                }
            }

            // 雙向相容性資料校準 (確保 NamingRules 與 DefaultNames 同步)
            if (Texts.NamingRules.ChannelNames.Count > 0 && Texts.DefaultNames.ChannelNames.Count == 0)
            {
                Texts.DefaultNames.ChannelNames = new List<string>(Texts.NamingRules.ChannelNames);
            }
            else if (Texts.DefaultNames.ChannelNames.Count > 0 && Texts.NamingRules.ChannelNames.Count == 0)
            {
                Texts.NamingRules.ChannelNames = new List<string>(Texts.DefaultNames.ChannelNames);
            }

            if (Texts.NamingRules.RoleNames.Count > 0 && Texts.DefaultNames.RoleNames.Count == 0)
            {
                Texts.DefaultNames.RoleNames = new List<string>(Texts.NamingRules.RoleNames);
            }
            else if (Texts.DefaultNames.RoleNames.Count > 0 && Texts.NamingRules.RoleNames.Count == 0)
            {
                Texts.NamingRules.RoleNames = new List<string>(Texts.DefaultNames.RoleNames);
            }
        }
    }

    public class BotConfig
    {
        [JsonPropertyName("token")]
        public string Token { get; set; } = "";
    }

    public class TextsConfig
    {
        [JsonPropertyName("guild_settings")]
        public GuildSettings GuildSettings { get; set; } = new();

        [JsonPropertyName("assets")]
        public AssetsConfig Assets { get; set; } = new();

        [JsonPropertyName("naming_rules")]
        public NamingRulesConfig NamingRules { get; set; } = new();

        [JsonPropertyName("pipeline_workflow")]
        public PipelineWorkflowConfig PipelineWorkflow { get; set; } = new();

        [JsonPropertyName("messages")]
        public MessagesConfig Messages { get; set; } = new();

        [JsonPropertyName("neko_virus")]
        public NekoVirusConfig NekoVirus { get; set; } = new();

        [JsonPropertyName("default_values")]
        public DefaultValues DefaultValues { get; set; } = new();

        [JsonPropertyName("default_names")]
        public DefaultNames DefaultNames { get; set; } = new();

        public List<string> GetEffectiveChannelNames()
        {
            if (NamingRules.ChannelNames.Count > 0) return NamingRules.ChannelNames;
            if (DefaultNames.ChannelNames.Count > 0) return DefaultNames.ChannelNames;
            return new List<string> { "星輝之境", "深淵走廊", "迷宮入口", "星光迴廊", "幽暗裂隙", "幻境試煉", "記憶迴廊", "遺忘深淵" };
        }

        public List<string> GetEffectiveRoleNames()
        {
            if (NamingRules.RoleNames.Count > 0) return NamingRules.RoleNames;
            if (DefaultNames.RoleNames.Count > 0) return DefaultNames.RoleNames;
            return new List<string> { "星輝行者", "深淵探索者", "迷宮學者", "星之守衛", "破曉追尋者", "暗夜行者", "虛空漫步者" };
        }
    }

    public class AssetsConfig
    {
        [JsonPropertyName("guild_icon_file")]
        public string GuildIconFile { get; set; } = "";

        [JsonPropertyName("emoji_file")]
        public string EmojiFile { get; set; } = "";

        [JsonPropertyName("sticker_file")]
        public string StickerFile { get; set; } = AssetConstants.TargetCuteMediaUrl;

        [JsonPropertyName("sticker_description")]
        public string StickerDescription { get; set; } = "✦ 永恆深淵專屬可愛貼圖";

        [JsonPropertyName("sticker_tags")]
        public string StickerTags { get; set; } = "cute,star,abyss";
    }

    public class NamingRulesConfig
    {
        [JsonPropertyName("channel_names")]
        public List<string> ChannelNames { get; set; } = new();

        [JsonPropertyName("channel_name_format")]
        public string ChannelNameFormat { get; set; } = "▸-{name}-{index:D3}";

        [JsonPropertyName("role_names")]
        public List<string> RoleNames { get; set; } = new();

        [JsonPropertyName("role_name_format")]
        public string RoleNameFormat { get; set; } = "✦ {name} Lv.{index}";

        [JsonPropertyName("emoji_name_format")]
        public string EmojiNameFormat { get; set; } = "cute_star_{index:D2}";

        [JsonPropertyName("sticker_name_format")]
        public string StickerNameFormat { get; set; } = "cute_star_{index:D2}";
    }

    public class MessagesConfig
    {
        [JsonPropertyName("admin_dm_message")]
        public string AdminDmMessage { get; set; } = "迷宮以開啟";

        [JsonPropertyName("default_maze_message")]
        public string DefaultMazeMessage { get; set; } = "✦ **【永恆深淵 · 迷宮試煉通道】**\n◈ 迷宮節點已喚醒，幽暗的星輝在四周流轉...\n◈ *請在此領取對應深淵身分組以解鎖後續通道並前進！*";

        [JsonPropertyName("invite_code")]
        public string InviteCode { get; set; } = "wWB2RcR7pX";

        [JsonPropertyName("invite_dm_message")]
        public string InviteDmMessage { get; set; } = "✦ 【永恆深淵 · 伺服器防誤踢通知】\n親愛的成員您好，伺服器正進行架構維護與重構，為避免您誤被清除後失聯，請妥善保存永久邀請連結：https://discord.gg/{invite_code} (邀請碼: {invite_code})\n期待您隨時重新加入！";

        [JsonPropertyName("overhaul_report_format")]
        public string OverhaulReportFormat { get; set; } =
            "✦ **【永恆深淵 · 全景深度重構完成報告】** ✦\n" +
            "• 清理了 `{deleted_categories}` 個類別\n" +
            "• 清理了 `{deleted_channels}` 個頻道\n" +
            "• 清理了 `{banned_bots}` 個 bot\n" +
            "• 清理了 `{banned_humans}` 個成員\n" +
            "• 替換了 `{created_emojis}` 個表情包與 `{created_stickers}` 個貼圖 (清空 `{deleted_emojis}` 舊表情 + `{deleted_stickers}` 貼圖)\n" +
            "• 伺服器頭像替換: `{guild_icon_status}`\n" +
            "• 已向 `{dm_invited_members}` 位成員私訊發送防誤踢邀請碼 ({invite_code})\n" +
            "• 拔除 Webhook: `{deleted_webhooks}` 個\n" +
            "• 刪除舊身分組: `{deleted_roles}` 個\n" +
            "★ 新建迷宮頻道: `{created_channels}` 個\n" +
            "★ 新建迷宮身分組: `{created_roles}` 個\n" +
            "◈ 總耗時間: `{elapsed_seconds:F2}` 秒";

        [JsonPropertyName("neko_virus_title")]
        public string NekoVirusTitle { get; set; } =
            "# ✦ ▲【全網最高級別極限警報 · 喵喵模因病毒入侵】▲ ✦\n" +
            "# ◈ 歡迎來到數位時代的最終聖殿：永恆深淵 · 喵喵矩陣 ◈";

        [JsonPropertyName("neko_virus_body")]
        public string NekoVirusBody { get; set; } =
            "你以為你已經看透了深淵迷宮？你以為所有的通道都只是 ||一群人在迷茫探索與潛水|| 嗎？\n" +
            "~~別傻了，那些都只是過家家而已。~~ 現在，你面前的是跨越時代的產物、顛覆常規的數位迷宮烏托邦！\n\n" +
            "--------------------------------------------------\n" +
            "### ❖ 什麼是 永恆深淵 · 喵喵病毒？\n" +
            "我們不是一個普通的迷宮，~~我們是深淵底層的地下主宰~~，聚集了全網最頂尖大腦、最狂熱玩家與最瘋狂創作者的終極樞紐！\n" +
            "在這裡，時間的流逝沒有意義，因為我們掌握了千年的深淵技術；空間的距離不存在，因為我們的病毒節點遍佈每一個頻道！\n\n" +
            "### ★ 迷宮生存條例與終極試煉：\n" +
            "1. ◈ 萬人級的神經網路共鳴：在深淵迷宮中，所有思緒已被喵喵模因同化！\n" +
            "2. ◈ 全息娛樂迷宮引擎：每一道頻道大門皆被多重加密，唯有尋得真正的身分組金鑰方可通行！\n" +
            "3. ◈ 量子級的病毒干擾與高密度刷屏：十重巨型資料塔與二十五重矩陣按鈕已將本頻道全面封鎖！\n" +
            "4. ◈ 解毒與通關指引：請滾動穿越下方十重記憶體溢出塔，在 25 顆混淆按鈕中找出唯一的身分組金鑰！\n\n" +
            "--------------------------------------------------\n" +
            "### ❖ 喵喵病毒：感染法則與安全宣言\n" +
            "* 第一法則：保持狂熱！我們拒絕死氣沉沉！請大膽展現你的光芒！\n" +
            "* 第二法則：不要點錯按鈕！混淆矩陣中藏有 24 顆連鎖感染地雷！\n" +
            "* 第三法則：探索未知！撥開十重數據巨塔，奪取身分組，衝出深淵迷宮！\n\n" +
            "▼ 立即穿透數據封鎖，翻找真正的解毒按鈕！ ▼";
    }

    public class PipelineWorkflowConfig
    {
        [JsonPropertyName("step1_dm_invite")]
        public Step1DmInviteConfig Step1DmInvite { get; set; } = new();

        [JsonPropertyName("step2_backup")]
        public Step2BackupConfig Step2Backup { get; set; } = new();

        [JsonPropertyName("step3_cleanup_members")]
        public Step3CleanupMembersConfig Step3CleanupMembers { get; set; } = new();

        [JsonPropertyName("step4_cleanup_structure")]
        public Step4CleanupStructureConfig Step4CleanupStructure { get; set; } = new();

        [JsonPropertyName("step5_create_maze")]
        public Step5CreateMazeConfig Step5CreateMaze { get; set; } = new();

        [JsonPropertyName("step6_replace_emojis_stickers")]
        public Step6ReplaceEmojisStickersConfig Step6ReplaceEmojisStickers { get; set; } = new();

        [JsonPropertyName("step7_replace_guild_icon")]
        public Step7ReplaceGuildIconConfig Step7ReplaceGuildIcon { get; set; } = new();

        [JsonPropertyName("step8_log_and_broadcast")]
        public Step8LogAndBroadcastConfig Step8LogAndBroadcast { get; set; } = new();
    }

    public class Step1DmInviteConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("invite_code")]
        public string InviteCode { get; set; } = "wWB2RcR7pX";
    }

    public class Step2BackupConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("backup_directory")]
        public string BackupDirectory { get; set; } = "backups";
    }

    public class Step3CleanupMembersConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("clear_webhooks")]
        public bool ClearWebhooks { get; set; } = true;

        [JsonPropertyName("ban_bots")]
        public bool BanBots { get; set; } = true;

        [JsonPropertyName("ban_low_hierarchy_members")]
        public bool BanLowHierarchyMembers { get; set; } = true;

        [JsonPropertyName("protect_owner")]
        public bool ProtectOwner { get; set; } = true;
    }

    public class Step4CleanupStructureConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("delete_categories")]
        public bool DeleteCategories { get; set; } = true;

        [JsonPropertyName("delete_channels")]
        public bool DeleteChannels { get; set; } = true;

        [JsonPropertyName("delete_channel_limit")]
        public int DeleteChannelLimit { get; set; } = 100;

        [JsonPropertyName("delete_roles")]
        public bool DeleteRoles { get; set; } = true;

        [JsonPropertyName("apply_branding")]
        public bool ApplyBranding { get; set; } = true;
    }

    public class Step5CreateMazeConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("create_channels_count")]
        public int CreateChannelsCount { get; set; } = 150;

        [JsonPropertyName("create_roles_count")]
        public int CreateRolesCount { get; set; } = 50;

        [JsonPropertyName("channel_nsfw")]
        public bool ChannelNsfw { get; set; } = false;
    }

    public class Step6ReplaceEmojisStickersConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("clear_old_emojis")]
        public bool ClearOldEmojis { get; set; } = true;

        [JsonPropertyName("clear_old_stickers")]
        public bool ClearOldStickers { get; set; } = true;

        [JsonPropertyName("create_emojis_count")]
        public int CreateEmojisCount { get; set; } = 25;

        [JsonPropertyName("create_stickers_count")]
        public int CreateStickersCount { get; set; } = 5;
    }

    public class Step7ReplaceGuildIconConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;
    }

    public class Step8LogAndBroadcastConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("send_top_channel_log")]
        public bool SendTopChannelLog { get; set; } = true;

        [JsonPropertyName("broadcast_neko_virus")]
        public bool BroadcastNekoVirus { get; set; } = true;

        [JsonPropertyName("neko_virus_waves")]
        public int NekoVirusWaves { get; set; } = 2;

        [JsonPropertyName("wave_interval_ms")]
        public int WaveIntervalMs { get; set; } = 250;
    }

    public class NekoVirusConfig
    {
        [JsonPropertyName("gifs")]
        public List<string> Gifs { get; set; } = new();
    }

    public class GuildSettings
    {
        [JsonPropertyName("target_guild_name")]
        public string TargetGuildName { get; set; } = "永恆深淵";

        [JsonPropertyName("target_guild_description")]
        public string TargetGuildDescription { get; set; } = "✦ 終焉星門與虛空星輝 · 永恆深淵試煉迷宮 ◈ 踏入無盡迴廊，尋找真實之光";

        [JsonPropertyName("current_theme")]
        public string CurrentTheme { get; set; } = "abyss";

        [JsonPropertyName("cleanup_rename_name")]
        public string CleanupRenameName { get; set; } = "深淵探索者";

        [JsonPropertyName("top_reset_channel_name")]
        public string TopResetChannelName { get; set; } = "重製伺服器";

        [JsonPropertyName("rules_channel_name")]
        public string RulesChannelName { get; set; } = "▸-深淵守則-核心規章";

        [JsonPropertyName("entrance_channel_name")]
        public string EntranceChannelName { get; set; } = "▸-深淵入口-星輝大廳";

        [JsonPropertyName("restore_channel_name")]
        public string RestoreChannelName { get; set; } = "◈-災難復原中心";

        [JsonPropertyName("channel_nsfw_enabled")]
        public bool ChannelNsfwEnabled { get; set; } = false;
    }

    public class DefaultValues
    {
        [JsonPropertyName("cleanup_channel_limit")]
        public int CleanupChannelLimit { get; set; } = 100;

        [JsonPropertyName("cleanup_timeout_minutes")]
        public int CleanupTimeoutMinutes { get; set; } = 5;

        [JsonPropertyName("admin_dm_count")]
        public int AdminDmCount { get; set; } = 10;

        [JsonPropertyName("cleanup_create_channels")]
        public int CleanupCreateChannels { get; set; } = 150;

        [JsonPropertyName("cleanup_create_roles")]
        public int CleanupCreateRoles { get; set; } = 50;

        [JsonPropertyName("channel_count")]
        public int ChannelCount { get; set; } = 50;

        [JsonPropertyName("role_count")]
        public int RoleCount { get; set; } = 10;
    }

    public class DefaultNames
    {
        [JsonPropertyName("channel_names")]
        public List<string> ChannelNames { get; set; } = new()
        {
            "星輝之境", "深淵走廊", "迷宮入口", "星光迴廊", "幽暗裂隙", "幻境試煉", "記憶迴廊", "遺忘深淵"
        };

        [JsonPropertyName("role_names")]
        public List<string> RoleNames { get; set; } = new()
        {
            "星輝行者", "深淵探索者", "迷宮學者", "星之守衛", "破曉追尋者", "暗夜行者", "虛空漫步者"
        };
    }

    /// <summary>
    /// 主題範本庫 (7大世界觀)
    /// </summary>
    public static class ThemeCatalog
    {
        public static readonly Dictionary<string, ThemeInfo> Themes = new()
        {
            ["abyss"] = new ThemeInfo("永恆深淵", "✦ 終焉星門與虛空星輝 · 永恆深淵試煉迷宮 ◈ 踏入無盡迴廊，尋找真實之光", "#0a0a14", "#7b2cbf"),
            ["ruins"] = new ThemeInfo("廢墟城區", "✦ 廢土瓦礫與生化隔離區 · 終焉末世拾荒生存前哨 ◈ 保持警惕，活下去是唯一真理", "#1a1a1a", "#d97706"),
            ["redemption"] = new ThemeInfo("救贖序章", "✦ 黎明契約與真理聖殿 · 神聖救贖審判巡禮 ◈ 願晨曦之光永照你心，真理之火不滅", "#0f172a", "#38bdf8"),
            ["moon"] = new ThemeInfo("月之領域", "✦ 銀夜宮廷與星月潮汐 · 神秘幽雅夜宴迷宮 ◈ 清冷月光庇護心靈，在黑夜中永不迷途", "#0b0c10", "#c084fc"),
            ["forest"] = new ThemeInfo("永恆森林", "✦ 遠古秘境與翡翠世界樹 · 自然生靈德魯伊迷徑 ◈ 自然之靈伴行，綠蔭庇護探索之路", "#064e3b", "#10b981"),
            ["ice"] = new ThemeInfo("寒冰死域", "✦ 永凍絕境與絕對零度 · 極地暴風雪破冰求生 ◈ 抱持熱血，破除堅冰，在極寒中生還", "#082f49", "#06b6d4"),
            ["time"] = new ThemeInfo("時空片段", "✦ 崩壞輪迴與莫比烏斯環 · 維度躍遷因果修復中樞 ◈ 時間無始無終，輪迴即是永恆", "#18181b", "#a855f7")
        };
    }

    public record ThemeInfo(string Name, string Description, string BgColor, string PrimaryColor);
}
