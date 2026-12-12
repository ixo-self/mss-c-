using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AbyssCore
{
    /// <summary>
    /// 全服架構重構核心管線引擎 (三段式階梯清理 + 兩階段多工並發流水線)
    /// 完整可配置自動執行順序:
    ///   步驟 1: 私訊身分組低於機器人之成員防誤踢邀請碼
    ///   步驟 2: 完整備份伺服器架構 JSON 檔案
    ///   步驟 3: 清理成員 (優先拔除 Webhook -> 優先封鎖外部 Bot -> 處分低階成員)
    ///   步驟 4: 清理舊類別、舊頻道、舊身分組並套用品牌主題
    ///   步驟 5: 並發極速建置迷宮頻道與迷宮身分組 (主動令牌桶控速)
    ///   步驟 6: 表情包清理與滿額替換 (清理舊表情貼圖，灌入專屬可愛表情包與貼圖)
    ///   步驟 7: 伺服器頭像替換 (套用主題頭像)
    ///   步驟 8: 最後在伺服器最頂端第一個頻道發布完整重構日誌 Log 與自動廣播喵喵病毒
    /// </summary>
    public sealed class PipelineEngine
    {
        private readonly DiscordApiClient _client;
        private readonly TextsConfig _texts;

        public PipelineEngine(DiscordApiClient client, TextsConfig texts)
        {
            _client = client;
            _texts = texts;
        }

        public async Task<PipelineReport> ExecuteFullOverhaulAsync(
            string guildId,
            string guildName,
            Action<string>? progressCallback = null,
            bool noKickMode = false)
        {
            var sw = Stopwatch.StartNew();
            var report = new PipelineReport { NoKickMode = noKickMode };
            var wf = _texts.PipelineWorkflow;

            if (noKickMode)
            {
                progressCallback?.Invoke("✦ [模式啟用] 目前為【不踢人模式】：將跳過成員掃描、防誤踢私訊與成員處分，保留全體成員，其餘步驟照常執行。");
            }

            // -----------------------------------------------------------------
            // 前置作業：伺服器資訊分析與身分組位階判定
            // -----------------------------------------------------------------
            var roles = await _client.GetGuildRolesAsync(guildId);
            var targetBots = new List<string>();
            var targetHumans = new List<string>();

            if (!noKickMode)
            {
                progressCallback?.Invoke("✦ [前置分析] 正在解析伺服器權限結構與身分組位階...");

                var guildObj = await _client.GetGuildAsync(guildId);
                string ownerId = guildObj?.TryGetProperty("owner_id", out var oProp) == true ? oProp.GetString() ?? "" : "";

                var rolePosMap = new Dictionary<string, int>();
                foreach (var r in roles)
                {
                    string rid = r.GetProperty("id").GetString()!;
                    int pos = r.TryGetProperty("position", out var pProp) ? pProp.GetInt32() : 0;
                    rolePosMap[rid] = pos;
                }

                var me = await _client.GetCurrentUserAsync();
                string myId = me?.GetProperty("id").GetString() ?? "";

                var members = await _client.GetGuildMembersAsync(guildId);

                // 計算機器人自身的最高身分組位階
                int botMaxPos = 0;
                var botMember = members.FirstOrDefault(m => m.TryGetProperty("user", out var u) && u.GetProperty("id").GetString() == myId);
                if (botMember.ValueKind == JsonValueKind.Object && botMember.TryGetProperty("roles", out var bRoles))
                {
                    foreach (var rEl in bRoles.EnumerateArray())
                    {
                        string rid = rEl.GetString()!;
                        if (rolePosMap.TryGetValue(rid, out int pos) && pos > botMaxPos)
                        {
                            botMaxPos = pos;
                        }
                    }
                }
                else
                {
                    var bMem = await _client.GetGuildMemberAsync(guildId, myId);
                    if (bMem.HasValue && bMem.Value.TryGetProperty("roles", out var bRoles2))
                    {
                        foreach (var rEl in bRoles2.EnumerateArray())
                        {
                            string rid = rEl.GetString()!;
                            if (rolePosMap.TryGetValue(rid, out int pos) && pos > botMaxPos)
                            {
                                botMaxPos = pos;
                            }
                        }
                    }
                }

                // 篩選出低於機器人身分組之對象 (保護擁有者與機器人自身)
                foreach (var m in members)
                {
                    if (!m.TryGetProperty("user", out var userProp)) continue;
                    string uid = userProp.GetProperty("id").GetString()!;
                    if (uid == myId) continue;
                    if (wf.Step3CleanupMembers.ProtectOwner && uid == ownerId) continue;

                    int memMaxPos = 0;
                    if (m.TryGetProperty("roles", out var mRoles))
                    {
                        foreach (var rEl in mRoles.EnumerateArray())
                        {
                            string rid = rEl.GetString()!;
                            if (rolePosMap.TryGetValue(rid, out int pos) && pos > memMaxPos)
                            {
                                memMaxPos = pos;
                            }
                        }
                    }

                    bool canPurge = botMaxPos > 0 ? (memMaxPos < botMaxPos) : (memMaxPos == 0);
                    if (canPurge)
                    {
                        bool isBot = userProp.TryGetProperty("bot", out var bProp) && bProp.GetBoolean();
                        if (isBot)
                        {
                            targetBots.Add(uid);
                        }
                        else
                        {
                            targetHumans.Add(uid);
                        }
                    }
                }
            }

            // -----------------------------------------------------------------
            // 步驟 1: 私訊身分組低於 bot 的用戶 (發送防誤踢邀請碼)
            // -----------------------------------------------------------------
            if (noKickMode)
            {
                progressCallback?.Invoke("◈ [步驟 1/8] 【不踢人模式】已跳過掃描成員與私訊邀請碼步驟。");
            }
            else if (wf.Step1DmInvite.Enabled)
            {
                if (targetHumans.Count > 0)
                {
                    string inviteCode = !string.IsNullOrWhiteSpace(wf.Step1DmInvite.InviteCode)
                        ? wf.Step1DmInvite.InviteCode
                        : (!string.IsNullOrWhiteSpace(_texts.Messages.InviteCode) ? _texts.Messages.InviteCode : "wWB2RcR7pX");

                    progressCallback?.Invoke($"◈ [步驟 1/8] 正在向 {targetHumans.Count} 位低階成員私訊發送防誤踢邀請碼 ({inviteCode})...");
                    string dmNotice = _texts.Messages.InviteDmMessage.Replace("{invite_code}", inviteCode);

                    var dmTasks = targetHumans.Select(uid => Task.Run(async () =>
                    {
                        try
                        {
                            string? dmId = await _client.CreateDmChannelAsync(uid);
                            if (!string.IsNullOrEmpty(dmId))
                            {
                                if (await _client.SendMessageAsync(dmId, dmNotice))
                                {
                                    Interlocked.Increment(ref report.DmInvitedMembers);
                                }
                            }
                        }
                        catch
                        {
                            // 忽略個別用戶關閉私訊之異常
                        }
                    }));
                    await Task.WhenAll(dmTasks);
                    progressCallback?.Invoke($"  ✔ [邀請碼私訊] 私訊送達完成: 成功向 {report.DmInvitedMembers}/{targetHumans.Count} 位成員發送防誤踢通知。");
                }
            }
            else
            {
                progressCallback?.Invoke("◈ [步驟 1/8] 依據設定跳過私訊邀請碼步驟。");
            }

            // -----------------------------------------------------------------
            // 步驟 2: 備份全服架構 JSON
            // -----------------------------------------------------------------
            if (wf.Step2Backup.Enabled)
            {
                progressCallback?.Invoke("◈ [步驟 2/8] 正在完整備份伺服器頻道、身分組與階級至 JSON 檔案...");
                try
                {
                    string outDir = string.IsNullOrWhiteSpace(wf.Step2Backup.BackupDirectory) ? "backups" : wf.Step2Backup.BackupDirectory;
                    string bPath = await GuildBackupManager.BackupGuildStructureAsync(_client, guildId, guildName, outDir);
                    report.BackupFilePath = bPath;
                    progressCallback?.Invoke($"  ✔ [前置備份] 備份成功: {System.IO.Path.GetFileName(bPath)}");
                }
                catch (Exception ex)
                {
                    progressCallback?.Invoke($"  ▲ [前置備份] 備份略過: {ex.Message}");
                }
            }
            else
            {
                progressCallback?.Invoke("◈ [步驟 2/8] 依據設定跳過伺服器架構備份步驟。");
            }

            // -----------------------------------------------------------------
            // 步驟 3: 清理成員 (拔除 Webhook -> 封鎖外部 Bot -> 處分低階成員)
            // -----------------------------------------------------------------
            if (wf.Step3CleanupMembers.Enabled)
            {
                progressCallback?.Invoke("✦ [步驟 3/8] 啟動成員清理流水線：拔除 Webhook -> 封鎖外部 Bot -> 處分低階成員...");

                // 3.1 優先清理 Webhooks
                if (wf.Step3CleanupMembers.ClearWebhooks)
                {
                    report.DeletedWebhooks = await _client.ClearAllWebhooksAsync(guildId);
                    progressCallback?.Invoke($"  ✔ [成員階梯 1/3] 已成功拔除 {report.DeletedWebhooks} 個外部 Webhook 通道。");
                }

                // 3.2 優先封鎖外部 Bot
                if (noKickMode)
                {
                    progressCallback?.Invoke("  ◈ [不踢人模式] 已跳過封鎖外部 Bot 與處分低階成員，保留全體成員。");
                }
                else
                {
                    if (wf.Step3CleanupMembers.BanBots && targetBots.Count > 0)
                    {
                        progressCallback?.Invoke($"  ◈ [成員階梯 2/3] 正在優先封鎖 {targetBots.Count} 個外部 Bot (防管理 Bot 反制)...");
                        var botTasks = targetBots.Select(uid => Task.Run(async () =>
                        {
                            if (await _client.BanMemberAsync(guildId, uid))
                            {
                                Interlocked.Increment(ref report.BannedBots);
                            }
                        }));
                        await Task.WhenAll(botTasks);
                    }

                    // 3.3 全面封鎖身分組在機器人自身之下之全體成員
                    if (wf.Step3CleanupMembers.BanLowHierarchyMembers && targetHumans.Count > 0)
                    {
                        progressCallback?.Invoke($"  ❖ [成員階梯 3/3] 正在全面處分 {targetHumans.Count} 位低於機器人身分組之成員...");
                        var humanTasks = targetHumans.Select(uid => Task.Run(async () =>
                        {
                            if (await _client.BanMemberAsync(guildId, uid))
                            {
                                Interlocked.Increment(ref report.BannedHumans);
                            }
                        }));
                        await Task.WhenAll(humanTasks);
                    }
                }
            }
            else
            {
                progressCallback?.Invoke("✦ [步驟 3/8] 依據設定跳過成員與 Webhook 清理步驟。");
            }

            // -----------------------------------------------------------------
            // 步驟 4: 清理舊類別、舊頻道、舊身分組並套用品牌主題
            // -----------------------------------------------------------------
            if (wf.Step4CleanupStructure.Enabled)
            {
                progressCallback?.Invoke("✦ [步驟 4/8] 同步清理舊類別、舊頻道、舊身分組並套用主題名稱與描述...");

                var channels = await _client.GetGuildChannelsAsync(guildId);
                var categoryList = channels.Where(ch => ch.TryGetProperty("type", out var t) && t.GetInt32() == 4).ToList();
                var nonCategoryList = channels.Where(ch => !ch.TryGetProperty("type", out var t) || t.GetInt32() != 4).ToList();

                int chLimit = wf.Step4CleanupStructure.DeleteChannelLimit > 0
                    ? wf.Step4CleanupStructure.DeleteChannelLimit
                    : _texts.DefaultValues.CleanupChannelLimit;
                string targetName = _texts.GuildSettings.TargetGuildName;
                string targetDesc = _texts.GuildSettings.TargetGuildDescription;

                var tasks = new List<Task>();
                using var mfaCts = new CancellationTokenSource();
                int mfaNotified = 0;

                void HandleDeleteError(string err)
                {
                    if (err.Contains("code=60003", StringComparison.OrdinalIgnoreCase))
                    {
                        mfaCts.Cancel();
                        if (Interlocked.Exchange(ref mfaNotified, 1) == 0)
                        {
                            progressCallback?.Invoke("  ▲ [權限不足自動跳過] 此伺服器要求管理操作需啟用 2FA (code=60003)，已自動跳過剩餘舊架構刪除項目。");
                        }
                    }
                }

                if (wf.Step4CleanupStructure.DeleteCategories)
                {
                    var delCatTasks = categoryList.Select(ch =>
                    {
                        string cid = ch.GetProperty("id").GetString()!;
                        return Task.Run(async () =>
                        {
                            if (mfaCts.IsCancellationRequested) return;
                            if (await _client.DeleteChannelAsync(cid, HandleDeleteError))
                            {
                                Interlocked.Increment(ref report.DeletedCategories);
                            }
                        });
                    });
                    tasks.AddRange(delCatTasks);
                }

                if (wf.Step4CleanupStructure.DeleteChannels)
                {
                    var delChTasks = nonCategoryList.Take(chLimit).Select(ch =>
                    {
                        string cid = ch.GetProperty("id").GetString()!;
                        return Task.Run(async () =>
                        {
                            if (mfaCts.IsCancellationRequested) return;
                            if (await _client.DeleteChannelAsync(cid, HandleDeleteError))
                            {
                                Interlocked.Increment(ref report.DeletedChannels);
                            }
                        });
                    });
                    tasks.AddRange(delChTasks);
                }

                if (wf.Step4CleanupStructure.DeleteRoles)
                {
                    var delRoleTasks = roles.Where(r =>
                    {
                        string rName = r.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                        bool isManaged = r.TryGetProperty("managed", out var mProp) && mProp.GetBoolean();
                        return rName != "@everyone" && !isManaged;
                    }).Select(r =>
                    {
                        string rid = r.GetProperty("id").GetString()!;
                        return Task.Run(async () =>
                        {
                            if (mfaCts.IsCancellationRequested) return;
                            if (await _client.DeleteRoleAsync(guildId, rid, HandleDeleteError))
                            {
                                Interlocked.Increment(ref report.DeletedRoles);
                            }
                        });
                    });
                    tasks.AddRange(delRoleTasks);
                }

                if (wf.Step4CleanupStructure.ApplyBranding)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        report.GuildRenamed = await _client.ModifyGuildAsync(guildId, targetName, targetDesc);
                    }));
                }

                await Task.WhenAll(tasks);
            }
            else
            {
                progressCallback?.Invoke("✦ [步驟 4/8] 依據設定跳過舊架構清理與主題套用步驟。");
            }

            // -----------------------------------------------------------------
            // 步驟 5: 並發極速建置迷宮頻道與迷宮身分組 (主動令牌桶控速)
            // -----------------------------------------------------------------
            if (wf.Step5CreateMaze.Enabled)
            {
                int targetChannels = wf.Step5CreateMaze.CreateChannelsCount > 0
                    ? wf.Step5CreateMaze.CreateChannelsCount
                    : _texts.DefaultValues.CleanupCreateChannels;
                int targetRoles = wf.Step5CreateMaze.CreateRolesCount > 0
                    ? wf.Step5CreateMaze.CreateRolesCount
                    : _texts.DefaultValues.CleanupCreateRoles;
                bool nsfw = wf.Step5CreateMaze.ChannelNsfw || _texts.GuildSettings.ChannelNsfwEnabled;

                progressCallback?.Invoke($"★ [步驟 5/8] 主動令牌桶控速：同步建立 {targetChannels} 個迷宮頻道 + {targetRoles} 個迷宮身分組 (NSFW: {(nsfw ? "開啟" : "關閉")})...");

                var chNamesPool = _texts.GetEffectiveChannelNames();
                var roleNamesPool = _texts.GetEffectiveRoleNames();
                string chFmt = string.IsNullOrWhiteSpace(_texts.NamingRules.ChannelNameFormat) ? "▸-{name}-{index:D3}" : _texts.NamingRules.ChannelNameFormat;
                string roleFmt = string.IsNullOrWhiteSpace(_texts.NamingRules.RoleNameFormat) ? "✦ {name} Lv.{index}" : _texts.NamingRules.RoleNameFormat;

                var createChTasks = Enumerable.Range(1, targetChannels).Select(i =>
                {
                    string pName = chNamesPool[i % chNamesPool.Count];
                    string name = chFmt
                        .Replace("{name}", pName)
                        .Replace("{index:D3}", i.ToString("D3"))
                        .Replace("{index:D2}", i.ToString("D2"))
                        .Replace("{index}", i.ToString());
                    return Task.Run(async () =>
                    {
                        var cid = await _client.CreateChannelAsync(guildId, name, type: 0, nsfw: nsfw);
                        if (cid != null)
                        {
                            Interlocked.Increment(ref report.CreatedChannels);
                        }
                    });
                });

                var createRoleTasks = Enumerable.Range(1, targetRoles).Select(i =>
                {
                    string pName = roleNamesPool[i % roleNamesPool.Count];
                    string name = roleFmt
                        .Replace("{name}", pName)
                        .Replace("{index:D3}", i.ToString("D3"))
                        .Replace("{index:D2}", i.ToString("D2"))
                        .Replace("{index}", i.ToString());
                    int color = Random.Shared.Next(0x100000, 0xFFFFFF);
                    return Task.Run(async () =>
                    {
                        var rid = await _client.CreateRoleAsync(guildId, name, color);
                        if (rid != null)
                        {
                            Interlocked.Increment(ref report.CreatedRoles);
                        }
                    });
                });

                await Task.WhenAll(createChTasks.Concat(createRoleTasks));
            }
            else
            {
                progressCallback?.Invoke("★ [步驟 5/8] 依據設定跳過迷宮頻道與身分組建置步驟。");
            }

            // -----------------------------------------------------------------
            // 步驟 6: 表情包清理與替換 (先替換表情包與貼圖)
            // -----------------------------------------------------------------
            if (wf.Step6ReplaceEmojisStickers.Enabled)
            {
                progressCallback?.Invoke("❖ [步驟 6/8] 正在清理現有自訂表情/貼圖並滿額填入專屬可愛表情包與貼圖...");
                try
                {
                    var delTasks = new List<Task>();

                    if (wf.Step6ReplaceEmojisStickers.ClearOldEmojis)
                    {
                        var emojis = await _client.GetGuildEmojisAsync(guildId);
                        var delEmojiTasks = emojis.Select(e =>
                        {
                            string eid = e.GetProperty("id").GetString()!;
                            return Task.Run(async () =>
                            {
                                if (await _client.DeleteEmojiAsync(guildId, eid))
                                {
                                    Interlocked.Increment(ref report.DeletedEmojis);
                                }
                            });
                        });
                        delTasks.AddRange(delEmojiTasks);
                    }

                    if (wf.Step6ReplaceEmojisStickers.ClearOldStickers)
                    {
                        var stickers = await _client.GetGuildStickersAsync(guildId);
                        var delStickerTasks = stickers.Select(s =>
                        {
                            string sid = s.GetProperty("id").GetString()!;
                            return Task.Run(async () =>
                            {
                                if (await _client.DeleteStickerAsync(guildId, sid))
                                {
                                    Interlocked.Increment(ref report.DeletedStickers);
                                }
                            });
                        });
                        delTasks.AddRange(delStickerTasks);
                    }

                    await Task.WhenAll(delTasks);

                    // 建立表情包 (支援自訂圖片路徑 / URL / Base64)
                    int targetEmojis = wf.Step6ReplaceEmojisStickers.CreateEmojisCount;
                    if (targetEmojis > 0)
                    {
                        string emojiBase64 = await AssetLoader.LoadEmojiBase64Async(_texts.Assets.EmojiFile, ConfigManager.BasePath);
                        string emojiFmt = string.IsNullOrWhiteSpace(_texts.NamingRules.EmojiNameFormat) ? "cute_star_{index:D2}" : _texts.NamingRules.EmojiNameFormat;

                        var createEmojiTasks = Enumerable.Range(1, targetEmojis).Select(i =>
                        {
                            string ename = emojiFmt
                                .Replace("{index:D2}", i.ToString("D2"))
                                .Replace("{index:D3}", i.ToString("D3"))
                                .Replace("{index}", i.ToString());
                            return Task.Run(async () =>
                            {
                                if (await _client.CreateEmojiAsync(guildId, ename, emojiBase64))
                                {
                                    Interlocked.Increment(ref report.CreatedEmojis);
                                }
                            });
                        });
                        await Task.WhenAll(createEmojiTasks);
                    }

                    // 建立自訂貼圖 (支援自訂媒體檔案 / URL)
                    int targetStickers = wf.Step6ReplaceEmojisStickers.CreateStickersCount;
                    if (targetStickers > 0)
                    {
                        var stickerBytes = await AssetLoader.LoadStickerBytesAsync(_texts.Assets.StickerFile, _client, ConfigManager.BasePath);
                        if (stickerBytes != null && stickerBytes.Length > 0)
                        {
                            string stickerFmt = string.IsNullOrWhiteSpace(_texts.NamingRules.StickerNameFormat) ? "cute_star_{index:D2}" : _texts.NamingRules.StickerNameFormat;
                            string sDesc = string.IsNullOrWhiteSpace(_texts.Assets.StickerDescription) ? "✦ 永恆深淵專屬可愛貼圖" : _texts.Assets.StickerDescription;
                            string sTags = string.IsNullOrWhiteSpace(_texts.Assets.StickerTags) ? "cute,star,abyss" : _texts.Assets.StickerTags;

                            var createStickerTasks = Enumerable.Range(1, targetStickers).Select(i =>
                            {
                                string sname = stickerFmt
                                    .Replace("{index:D2}", i.ToString("D2"))
                                    .Replace("{index:D3}", i.ToString("D3"))
                                    .Replace("{index}", i.ToString());
                                return Task.Run(async () =>
                                {
                                    if (await _client.CreateStickerAsync(guildId, sname, stickerBytes, sDesc, sTags))
                                    {
                                        Interlocked.Increment(ref report.CreatedStickers);
                                    }
                                });
                            });
                            await Task.WhenAll(createStickerTasks);
                        }
                    }

                    progressCallback?.Invoke($"  ✔ [表情與貼圖置換] 清理 {report.DeletedEmojis} 個舊表情、{report.DeletedStickers} 個舊貼圖，灌入 {report.CreatedEmojis}/{targetEmojis} 個表情包與 {report.CreatedStickers}/{targetStickers} 個自訂貼圖！");
                }
                catch (Exception ex)
                {
                    progressCallback?.Invoke($"  ▲ [表情與貼圖置換] 略過: {ex.Message}");
                }
            }
            else
            {
                progressCallback?.Invoke("❖ [步驟 6/8] 依據設定跳過表情包與貼圖置換步驟。");
            }

            // -----------------------------------------------------------------
            // 步驟 7: 伺服器頭像替換 (替換伺服器頭像)
            // -----------------------------------------------------------------
            if (wf.Step7ReplaceGuildIcon.Enabled)
            {
                progressCallback?.Invoke("✦ [步驟 7/8] 正在替換伺服器頭像為專屬星門主題頭像...");
                try
                {
                    string iconBase64 = await AssetLoader.LoadIconBase64Async(_texts.Assets.GuildIconFile, ConfigManager.BasePath);
                    report.GuildIconUpdated = await _client.ModifyGuildIconAsync(guildId, iconBase64);
                    progressCallback?.Invoke(report.GuildIconUpdated
                        ? "  ✔ [頭像替換] 伺服器專屬深淵星門頭像套用成功！"
                        : "  ▲ [頭像替換] 頭像更新失敗或無權限。");
                }
                catch (Exception ex)
                {
                    progressCallback?.Invoke($"  ▲ [頭像替換] 略過: {ex.Message}");
                }
            }
            else
            {
                progressCallback?.Invoke("✦ [步驟 7/8] 依據設定跳過伺服器頭像替換步驟。");
            }

            report.ElapsedSeconds = sw.Elapsed.TotalSeconds;

            // -----------------------------------------------------------------
            // 步驟 8: 最後發送 log 到伺服器第一個頻道 (最上面的頻道) 並觸發廣播
            // -----------------------------------------------------------------
            if (wf.Step8LogAndBroadcast.Enabled)
            {
                progressCallback?.Invoke("✦ [步驟 8/8] 正在尋找伺服器最頂部頻道並發布最終重構日誌...");
                try
                {
                    var updatedChannels = await _client.GetGuildChannelsAsync(guildId);
                    var textChannels = updatedChannels
                        .Where(ch => ch.TryGetProperty("type", out var t) && t.GetInt32() == 0)
                        .OrderBy(ch => ch.TryGetProperty("position", out var p) ? p.GetInt32() : 0)
                        .ToList();

                    if (textChannels.Count > 0)
                    {
                        string topChannelId = textChannels[0].GetProperty("id").GetString()!;
                        report.TopChannelId = topChannelId;

                        if (wf.Step8LogAndBroadcast.SendTopChannelLog)
                        {
                            string logTemplate = !string.IsNullOrWhiteSpace(_texts.Messages.OverhaulReportFormat)
                                ? _texts.Messages.OverhaulReportFormat
                                : "✦ **【永恆深淵 · 全景深度重構完成報告】** ✦\n" +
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

                            string inviteCode = !string.IsNullOrWhiteSpace(wf.Step1DmInvite.InviteCode)
                                ? wf.Step1DmInvite.InviteCode
                                : (!string.IsNullOrWhiteSpace(_texts.Messages.InviteCode) ? _texts.Messages.InviteCode : "wWB2RcR7pX");
                            string iconStatus = report.GuildIconUpdated ? "✔ 已套用深淵專屬星門主題頭像" : "▲ 維持原樣";

                            string logContent = logTemplate
                                .Replace("{deleted_categories}", report.DeletedCategories.ToString())
                                .Replace("{deleted_channels}", report.DeletedChannels.ToString())
                                .Replace("{banned_bots}", report.BannedBots.ToString())
                                .Replace("{banned_humans}", report.BannedHumans.ToString())
                                .Replace("{created_emojis}", report.CreatedEmojis.ToString())
                                .Replace("{created_stickers}", report.CreatedStickers.ToString())
                                .Replace("{deleted_emojis}", report.DeletedEmojis.ToString())
                                .Replace("{deleted_stickers}", report.DeletedStickers.ToString())
                                .Replace("{guild_icon_status}", iconStatus)
                                .Replace("{dm_invited_members}", report.DmInvitedMembers.ToString())
                                .Replace("{invite_code}", inviteCode)
                                .Replace("{deleted_webhooks}", report.DeletedWebhooks.ToString())
                                .Replace("{deleted_roles}", report.DeletedRoles.ToString())
                                .Replace("{created_channels}", report.CreatedChannels.ToString())
                                .Replace("{created_roles}", report.CreatedRoles.ToString())
                                .Replace("{elapsed_seconds:F2}", report.ElapsedSeconds.ToString("F2"))
                                .Replace("{elapsed_seconds}", report.ElapsedSeconds.ToString("F2"));

                            bool logSent = await _client.SendMessageAsync(topChannelId, logContent);
                            if (logSent)
                            {
                                report.TopChannelLogged = true;
                                progressCallback?.Invoke($"✔ [步驟 8/8] 成功將日誌寫入伺服器最頂部頻道 (ID: {topChannelId})！");
                            }
                        }

                        // 8.2 後置觸發: 自動向全伺服器所有文字頻道投放喵喵病毒
                        if (wf.Step8LogAndBroadcast.BroadcastNekoVirus)
                        {
                            int waves = Math.Max(1, wf.Step8LogAndBroadcast.NekoVirusWaves);
                            int intervalMs = Math.Max(50, wf.Step8LogAndBroadcast.WaveIntervalMs);

                            progressCallback?.Invoke($"✦ [自動觸發] 正在向全服 {textChannels.Count} 個文字頻道各投放 {waves} 輪【喵喵病毒迷宮訊息】(10 巨型 Embed + 10 組 cute.gif + 25 重按鈕)...");
                            var nekoGifs = ConfigManager.GetNekoGifs();
                            int totalVirusSent = 0;
                            var virusTasks = textChannels.Select(ch =>
                            {
                                string cid = ch.GetProperty("id").GetString()!;
                                string cname = ch.TryGetProperty("name", out var np) ? np.GetString() ?? "迷宮節點" : "迷宮節點";
                                return Task.Run(async () =>
                                {
                                    for (int wave = 1; wave <= waves; wave++)
                                    {
                                        var nekoPayload = BuildNekoVirusPayload(wave, waves, cname, nekoGifs, _texts);
                                        if (await _client.SendComplexMessageAsync(cid, nekoPayload))
                                        {
                                            Interlocked.Increment(ref totalVirusSent);
                                        }
                                        if (wave < waves)
                                        {
                                            await Task.Delay(intervalMs);
                                        }
                                    }
                                });
                            });
                            await Task.WhenAll(virusTasks);
                            report.NekoVirusWavesSent = totalVirusSent;
                            progressCallback?.Invoke($"✔ [喵喵病毒全服投放完畢] 已向 {textChannels.Count} 個文字頻道累計發送共 {totalVirusSent} 則巨型病毒矩陣！");
                        }
                    }
                }
                catch (Exception ex)
                {
                    progressCallback?.Invoke($"▲ [步驟 8/8] 日誌發送略過: {ex.Message}");
                }
            }
            else
            {
                progressCallback?.Invoke("✦ [步驟 8/8] 依據設定跳過日誌發送與喵喵病毒全服投放。");
            }

            sw.Stop();
            report.ElapsedSeconds = sw.Elapsed.TotalSeconds;
            return report;
        }

        /// <summary>
        /// 構建「永恆深淵 · 喵喵模因病毒」視覺極限霸屏巨型 Payload:
        /// 1. 約 1200 字元病毒警報文本 (全純文字符號，嚴禁 Emoji)
        /// 2. 10 個巨型 Embed (嵌入 10 組不同 GIF 媒體連結，區塊 4-10 包含二進制黑柱塔 █ 與 ▓)
        /// 3. 25 顆混淆按鈕矩陣 (5x5): 含身分組領取假裝鈕與連鎖地雷
        /// </summary>
        public static object BuildNekoVirusPayload(int waveIndex, int totalWaves, string channelName, List<string> gifUrls, TextsConfig? texts = null)
        {
            string? title = texts?.Messages?.NekoVirusTitle;
            if (string.IsNullOrWhiteSpace(title))
            {
                title = "# ✦ ▲【全網最高級別極限警報 · 喵喵模因病毒入侵】▲ ✦\n# ◈ 歡迎來到數位時代的最終聖殿：永恆深淵 · 喵喵矩陣 ◈";
            }

            string? body = texts?.Messages?.NekoVirusBody;
            if (string.IsNullOrWhiteSpace(body))
            {
                body =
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

            string content = $"{title}\n[第 {waveIndex}/{totalWaves} 波超維度廣播] 目標節點：{channelName}\n\n{body}";

            var safeGifs = new List<string>(gifUrls);
            int gIdx = 0;
            while (safeGifs.Count < 10 && gIdx < AssetConstants.DefaultNekoVirusGifs.Length)
            {
                safeGifs.Add(AssetConstants.DefaultNekoVirusGifs[gIdx++]);
            }

            var embeds = new List<object>
            {
                new
                {
                    title = "✦ [區塊 1/10] 永恆深淵 · 喵喵病毒核心主機 ✦",
                    description = "|| 這裡是網路世界最後的庇護所，也是深淵迷宮的起點 ||\n▲ 請立即進行視網膜掃描與靈魂綁定！ ▲\n\n**[INITIALIZING SYSTEM...]** [MAZE CORE ONLINE]\n**[CONNECTING TO NEURAL NETWORK...]** [INFECTED]",
                    color = 16711680,
                    image = new { url = safeGifs[0] },
                    footer = new { text = "✦ 永恆深淵 · 喵喵模因病毒矩陣 ✦" }
                },
                new
                {
                    title = "◈ [區塊 2/10] 系統核心分區架構 · 模因污染區 ◈",
                    description = "**[ALPHA] 區域 Alpha：神經漫遊者集散地 (Neural Hub)**\n* 日夜不休的迷宮數據流：無論你是誰，這裡永遠有熱情的靈魂！\n\n**[BETA] 區域 Beta：全息娛樂競技場 (Holo-Arena)**\n* 迷宮隊友配對系統：尋找你命中注定的通關夥伴！",
                    color = 16711680,
                    image = new { url = safeGifs[1] },
                    footer = new { text = "✦ 永恆深淵 · 喵喵模因病毒矩陣 ✦" }
                },
                new
                {
                    title = "❖ [區塊 3/10] 最高管理員特別加密聲明 ❖",
                    description = "> 「我們要在這個虛擬的世界裡，刻下屬於我們的深淵印記。」\n\n▲ 警告 ▲\n你的大腦已經開始分泌多巴胺，手指不受控制地想要點擊。\n不要抵抗，順應你的渴望！找出真正的解毒身分組！",
                    color = 16711680,
                    image = new { url = safeGifs[2] },
                    footer = new { text = "✦ 永恆深淵 · 喵喵模因病毒矩陣 ✦" }
                }
            };

            for (int i = 4; i <= 10; i++)
            {
                embeds.Add(new
                {
                    title = $"▲ [區塊 {i}/10] 系統超載崩潰警告 · 核心溢出 ▲",
                    color = 16711680,
                    image = new { url = safeGifs[i - 1] },
                    fields = new object[]
                    {
                        new
                        {
                            name = "▲ 記憶體核心溢出 [塔樓 A]",
                            value = ">>> █\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n█\n**[FATAL MEMORY OVERFLOW DETECTED]**\n_ _",
                            @inline = false
                        },
                        new
                        {
                            name = "▲ 網路頻寬熔毀 [塔樓 B]",
                            value = ">>> ▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n▓\n**[NETWORK OFFLINE // CORRUPTED]**\n_ _",
                            @inline = false
                        }
                    },
                    footer = new { text = $"✦ 永恆深淵 · 塔樓防線 0{i} ✦" }
                });
            }

            var decoyLabels = new string[]
            {
                "(=^･ω･^=) 喵嗚？",
                "(=`ω`=) 摸摸貓貓",
                "[感染度+100%]",
                "喵喵喵邀ㄇ咪喵喵喵邀...",
                "(=ｘェｘ=) 喵嗚！",
                "[解除警報 (假)]",
                "喵喵一咪喵一咪喵咪喵...",
                "✦ 偽造的身分組金鑰",
                "(=^･ｪ･^=) 呼嚕嚕...",
                "[點擊以格式化]",
                "喵嗚喵嗚喵嗚！",
                "[系統自毀按鈕]",
                "(=ﾟωﾟ=) 喵喵大軍",
                "[嘗試拔除病毒]",
                "咪嗚咪嗚喵！",
                "(=;ェ;=) 迷宮哭哭",
                "[下載解毒劑.exe]",
                "喵嗚~喵嗚~",
                "[連線終端節點]",
                "(=TωT=) 迷宮迷路",
                "✦ [真正的解毒金鑰]",
                "(=^--^=) 貓爪肉球",
                "[引爆迷宮核心]",
                "喵~~喵~~喵~~",
                "(=^._.^=) 喵喵萬歲"
            };

            var components = new List<object>();
            int btnIdx = 0;
            for (int row = 0; row < 5; row++)
            {
                var rowBtns = new List<object>();
                for (int col = 0; col < 5; col++)
                {
                    string label = decoyLabels[btnIdx % decoyLabels.Length];
                    rowBtns.Add(new
                    {
                        type = 2,
                        style = 2,
                        label = label,
                        custom_id = $"neko_btn_{waveIndex}_{btnIdx}"
                    });
                    btnIdx++;
                }
                components.Add(new
                {
                    type = 1,
                    components = rowBtns
                });
            }

            return new
            {
                content = content,
                embeds = embeds,
                components = components
            };
        }

        /// <summary>
        /// 向伺服器內所有真人管理員（含伺服器擁有者）批量發送私訊通知
        /// </summary>
        public async Task<(int TotalSent, int TargetTotal, int AdminCount)> SendDmToAdminsAsync(
            string guildId,
            int count = 10,
            string? message = null,
            Action<string>? progressCallback = null)
        {
            string content = string.IsNullOrWhiteSpace(message) ? "迷宮以開啟" : message;

            var guild = await _client.GetGuildAsync(guildId);
            string ownerId = guild?.TryGetProperty("owner_id", out var oProp) == true ? oProp.GetString() ?? "" : "";

            var roles = await _client.GetGuildRolesAsync(guildId);
            var adminRoleIds = new HashSet<string>();
            foreach (var r in roles)
            {
                string rid = r.GetProperty("id").GetString()!;
                if (r.TryGetProperty("permissions", out var pProp))
                {
                    if (ulong.TryParse(pProp.GetString(), out ulong permVal) && (permVal & 0x8) != 0)
                    {
                        adminRoleIds.Add(rid);
                    }
                }
            }

            var members = await _client.GetGuildMembersAsync(guildId);
            var me = await _client.GetCurrentUserAsync();
            string myId = me?.GetProperty("id").GetString() ?? "";

            var adminMembers = new List<string>();
            foreach (var m in members)
            {
                if (!m.TryGetProperty("user", out var u)) continue;
                string uid = u.GetProperty("id").GetString()!;
                if (uid == myId) continue;
                bool isBot = u.TryGetProperty("bot", out var b) && b.GetBoolean();
                if (isBot) continue;

                bool isAdmin = uid == ownerId;
                if (!isAdmin && m.TryGetProperty("roles", out var rArray))
                {
                    foreach (var rEl in rArray.EnumerateArray())
                    {
                        if (adminRoleIds.Contains(rEl.GetString()!))
                        {
                            isAdmin = true;
                            break;
                        }
                    }
                }

                if (isAdmin)
                {
                    adminMembers.Add(uid);
                }
            }

            if (adminMembers.Count == 0)
            {
                return (0, 0, 0);
            }

            int targetTotal = adminMembers.Count * count;
            progressCallback?.Invoke($"◈ 正在向 {adminMembers.Count} 位真人管理員建立私訊通道，每人發送 {count} 次 (共目標 {targetTotal} 則)...");

            int totalSent = 0;
            var tasks = adminMembers.Select(uid => Task.Run(async () =>
            {
                string? dmChId = await _client.CreateDmChannelAsync(uid);
                if (string.IsNullOrEmpty(dmChId)) return;

                for (int i = 0; i < count; i++)
                {
                    if (await _client.SendMessageAsync(dmChId, content))
                    {
                        Interlocked.Increment(ref totalSent);
                    }
                    if (count > 1)
                    {
                        await Task.Delay(120);
                    }
                }
            }));

            await Task.WhenAll(tasks);
            return (totalSent, targetTotal, adminMembers.Count);
        }

        /// <summary>
        /// 純淨清理模式：僅並發清理所有舊類別、舊頻道與舊身分組
        /// 不掃成員、不私訊、不踢人、不建立新頻道與身分組、不清理或替換表情與貼圖
        /// </summary>
        public async Task<PipelineReport> ExecuteCleanupOnlyAsync(
            string guildId,
            Action<string>? progressCallback = null)
        {
            var sw = Stopwatch.StartNew();
            var report = new PipelineReport { NoKickMode = true };

            progressCallback?.Invoke("✦ [純淨清理模式] 正在讀取伺服器類別、頻道與身分組清單...");

            var channels = await _client.GetGuildChannelsAsync(guildId);
            var roles = await _client.GetGuildRolesAsync(guildId);

            var categoryList = channels.Where(ch => ch.TryGetProperty("type", out var t) && t.GetInt32() == 4).ToList();
            var nonCategoryList = channels.Where(ch => !ch.TryGetProperty("type", out var t) || t.GetInt32() != 4).ToList();
            var deletableRoles = roles.Where(r =>
            {
                string rName = r.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                bool isManaged = r.TryGetProperty("managed", out var mProp) && mProp.GetBoolean();
                return rName != "@everyone" && !isManaged;
            }).ToList();

            progressCallback?.Invoke($"◈ [純淨清理模式] 開始並發清理：{categoryList.Count} 個類別、{nonCategoryList.Count} 個頻道、{deletableRoles.Count} 個身分組...");

            var errorCounts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            using var mfaCts = new CancellationTokenSource();
            int mfaNotified = 0;

            void RecordError(string category, string err)
            {
                errorCounts.AddOrUpdate($"[{category}] {err}", 1, (_, c) => c + 1);
                if (err.Contains("code=60003", StringComparison.OrdinalIgnoreCase))
                {
                    mfaCts.Cancel();
                    if (Interlocked.Exchange(ref mfaNotified, 1) == 0)
                    {
                        progressCallback?.Invoke("▲ [權限不足自動跳過] 此伺服器要求管理操作需啟用 2FA (code=60003)，已自動跳過剩餘清理項目。");
                    }
                }
            }

            var tasks = new List<Task>();

            tasks.AddRange(categoryList.Select(ch =>
            {
                string cid = ch.GetProperty("id").GetString()!;
                return Task.Run(async () =>
                {
                    if (mfaCts.IsCancellationRequested) return;
                    if (await _client.DeleteChannelAsync(cid, err => RecordError("類別", err)))
                    {
                        Interlocked.Increment(ref report.DeletedCategories);
                    }
                });
            }));

            tasks.AddRange(nonCategoryList.Select(ch =>
            {
                string cid = ch.GetProperty("id").GetString()!;
                return Task.Run(async () =>
                {
                    if (mfaCts.IsCancellationRequested) return;
                    if (await _client.DeleteChannelAsync(cid, err => RecordError("頻道", err)))
                    {
                        Interlocked.Increment(ref report.DeletedChannels);
                    }
                });
            }));

            tasks.AddRange(deletableRoles.Select(r =>
            {
                string rid = r.GetProperty("id").GetString()!;
                return Task.Run(async () =>
                {
                    if (mfaCts.IsCancellationRequested) return;
                    if (await _client.DeleteRoleAsync(guildId, rid, err => RecordError("身分組", err)))
                    {
                        Interlocked.Increment(ref report.DeletedRoles);
                    }
                });
            }));

            await Task.WhenAll(tasks);

            if (!errorCounts.IsEmpty)
            {
                var summaryLines = errorCounts
                    .OrderByDescending(kv => kv.Value)
                    .Select(kv => $"{kv.Key} x {kv.Value}")
                    .ToList();
                report.ErrorSummary = string.Join(" | ", summaryLines);
                progressCallback?.Invoke($"▲ [失敗診斷統計] {report.ErrorSummary}");
            }

            sw.Stop();
            report.ElapsedSeconds = sw.Elapsed.TotalSeconds;
            progressCallback?.Invoke($"✔ [純淨清理完成] 共清理 {report.DeletedCategories} 個類別、{report.DeletedChannels} 個頻道、{report.DeletedRoles} 個身分組，耗時 {report.ElapsedSeconds:F2} 秒。");
            return report;
        }
    }

    public class PipelineReport
    {
        public string? BackupFilePath { get; set; }
        public int DmInvitedMembers;
        public int DeletedWebhooks;
        public int BannedBots;
        public int BannedHumans;
        public int DeletedCategories;
        public int DeletedChannels;
        public int DeletedRoles;
        public int DeletedEmojis;
        public int DeletedStickers;
        public int CreatedEmojis;
        public int CreatedStickers;
        public bool GuildIconUpdated;
        public int CreatedChannels;
        public int CreatedRoles;
        public bool GuildRenamed;
        public bool TopChannelLogged;
        public int NekoVirusWavesSent;
        public string? TopChannelId { get; set; }
        public double ElapsedSeconds;
        public bool NoKickMode;
        public string? ErrorSummary { get; set; }
    }
}
