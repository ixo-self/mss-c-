using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace AbyssCore
{
    /// <summary>
    /// 資產載入中樞 (支援 本機檔案路徑、Web URL 與 Base64 Data URI，並提供離線安全回退)
    /// </summary>
    public static class AssetLoader
    {
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        /// <summary>
        /// 載入伺服器頭像 (支援本機檔案、HTTP/HTTPS 網址或 Base64 Data URI)
        /// 若為空或載入失敗，自動安全回退至內建高畫質星門主題頭像 (AssetConstants.AbyssIconBase64)
        /// </summary>
        public static async Task<string> LoadIconBase64Async(string? pathOrUrl, string? basePath = null)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl))
            {
                return AssetConstants.AbyssIconBase64;
            }

            try
            {
                // 1. 若已經是 Base64 Data URI 格式
                if (pathOrUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    return pathOrUrl;
                }

                // 2. 若為本機檔案路徑 (支援相對路徑與絕對路徑)
                string resolvedPath = pathOrUrl;
                if (!string.IsNullOrEmpty(basePath) && !Path.IsPathRooted(pathOrUrl))
                {
                    string candidate = Path.Combine(basePath, pathOrUrl);
                    if (File.Exists(candidate)) resolvedPath = candidate;
                }

                if (File.Exists(resolvedPath))
                {
                    byte[] bytes = await File.ReadAllBytesAsync(resolvedPath);
                    string ext = Path.GetExtension(resolvedPath).TrimStart('.').ToLowerInvariant();
                    string mime = ext switch
                    {
                        "jpg" or "jpeg" => "image/jpeg",
                        "gif" => "image/gif",
                        "webp" => "image/webp",
                        _ => "image/png"
                    };
                    return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                }

                // 3. 若為 HTTP / HTTPS 外部網址
                if (pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] bytes = await _httpClient.GetByteArrayAsync(pathOrUrl);
                    return $"data:image/png;base64,{Convert.ToBase64String(bytes)}";
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[!] 載入伺服器頭像圖示失敗 ({pathOrUrl}): {ex.Message}，已自動切換回內建預設資產。");
            }

            return AssetConstants.AbyssIconBase64;
        }

        /// <summary>
        /// 載入表情包圖片 (支援本機檔案、HTTP/HTTPS 網址或 Base64 Data URI)
        /// 若為空或載入失敗，自動安全回退至內建星輝結晶表情包 (AssetConstants.CuteEmojiBase64)
        /// </summary>
        public static async Task<string> LoadEmojiBase64Async(string? pathOrUrl, string? basePath = null)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl))
            {
                return AssetConstants.CuteEmojiBase64;
            }

            try
            {
                if (pathOrUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    return pathOrUrl;
                }

                string resolvedPath = pathOrUrl;
                if (!string.IsNullOrEmpty(basePath) && !Path.IsPathRooted(pathOrUrl))
                {
                    string candidate = Path.Combine(basePath, pathOrUrl);
                    if (File.Exists(candidate)) resolvedPath = candidate;
                }

                if (File.Exists(resolvedPath))
                {
                    byte[] bytes = await File.ReadAllBytesAsync(resolvedPath);
                    string ext = Path.GetExtension(resolvedPath).TrimStart('.').ToLowerInvariant();
                    string mime = ext switch
                    {
                        "jpg" or "jpeg" => "image/jpeg",
                        "gif" => "image/gif",
                        "webp" => "image/webp",
                        _ => "image/png"
                    };
                    return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                }

                if (pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] bytes = await _httpClient.GetByteArrayAsync(pathOrUrl);
                    return $"data:image/png;base64,{Convert.ToBase64String(bytes)}";
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[!] 載入表情包圖片失敗 ({pathOrUrl}): {ex.Message}，已自動切換回內建預設資產。");
            }

            return AssetConstants.CuteEmojiBase64;
        }

        /// <summary>
        /// 載入貼圖原始二進位位元組 (支援本機檔案或 HTTP/HTTPS 網址)
        /// </summary>
        public static async Task<byte[]?> LoadStickerBytesAsync(string? pathOrUrl, DiscordApiClient? client = null, string? basePath = null)
        {
            string target = string.IsNullOrWhiteSpace(pathOrUrl) ? AssetConstants.TargetCuteMediaUrl : pathOrUrl;

            try
            {
                string resolvedPath = target;
                if (!string.IsNullOrEmpty(basePath) && !Path.IsPathRooted(target))
                {
                    string candidate = Path.Combine(basePath, target);
                    if (File.Exists(candidate)) resolvedPath = candidate;
                }

                if (File.Exists(resolvedPath))
                {
                    return await File.ReadAllBytesAsync(resolvedPath);
                }

                if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (client != null)
                    {
                        var bytes = await client.GetStickerBytesFromUrlAsync(target);
                        if (bytes != null && bytes.Length > 0) return bytes;
                    }
                    return await _httpClient.GetByteArrayAsync(target);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[!] 載入貼圖資源失敗 ({target}): {ex.Message}");
            }

            // 最後嘗試從預設 URL 下載
            try
            {
                if (client != null)
                {
                    return await client.GetStickerBytesFromUrlAsync(AssetConstants.TargetCuteMediaUrl);
                }
                return await _httpClient.GetByteArrayAsync(AssetConstants.TargetCuteMediaUrl);
            }
            catch
            {
                return null;
            }
        }
    }
}
