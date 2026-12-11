using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LiteTrans
{
    public class DictEntry
    {
        public string Pos;      // 词性
        public string Mean;     // 释义
    }

    public class TransResult
    {
        public string Source = "";
        public string Text = "";                 // 译文
        public string Engine = "";
        public string SrcLang = "", TgtLang = "";
        public string PhoneticUk, PhoneticUs;
        public List<DictEntry> Dict = new List<DictEntry>();
        public string Error;
        public string FallbackNotice;
        public int ElapsedMs;
        public bool Ok { get { return string.IsNullOrEmpty(Error) && !string.IsNullOrEmpty(Text); } }
    }

    public static class Translator
    {
        /// <summary>根据翻译模式决定译入语言。</summary>
        public static string DecideTarget(string text, Config c)
        {
            var mode = c.GetTranslationMode();
            if (mode == "forward") return c.TargetLang;
            if (mode == "reverse") return c.PivotLang;

            bool srcIsCjk = TextPrep.CjkRatio(text) > 0.2;
            bool targetIsCjk = IsCjkLang(c.TargetLang);
            // 自动模式：译入与源语言书写系统相异的一方；若源语言已和主目标同系，改用备用语言。
            return srcIsCjk == targetIsCjk ? c.PivotLang : c.TargetLang;
        }

        private static bool IsCjkLang(string lang)
        {
            return lang == "zh" || lang == "zh-TW" || lang == "ja" || lang == "ko";
        }

        public static TransResult Translate(string raw, Config c)
        {
            return Translate(raw, c, true, null);
        }

        /// <summary>翻译入口；指定测试引擎时允许调用方限制回退范围。</summary>
        public static TransResult Translate(string raw, Config c, bool allowFallback, string requestedEngine)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var text = TextPrep.Clean(raw, c);
            var r = new TransResult { Source = text, TgtLang = DecideTarget(text, c) };

            if (string.IsNullOrWhiteSpace(text))
            {
                r.Error = "没有可翻译的内容";
                return r;
            }

            // 主引擎（失败则依次回退）
            var requested = string.IsNullOrWhiteSpace(requestedEngine) ? c.Engine : requestedEngine;
            // 旧版使用 "ai"，统一为第一项配置的稳定 ai:<id>，保证结果和历史记录能识别具体接口。
            requested = NormalizeEngineKey(requested, c);
            bool requestedConfigured = IsEngineConfigured(requested, c);
            if (!allowFallback && !requestedConfigured)
            {
                r.Error = MissingConfigNotice(requested, null, c);
                r.ElapsedMs = (int)sw.ElapsedMilliseconds;
                return r;
            }

            var order = allowFallback
                ? BuildChain(c)
                : new List<string> { requested };
            foreach (var eng in order)
            {
                // 每个引擎都复用同一个结果对象；清掉上一次尝试留下的字段，
                // 避免失败状态或部分译文影响下一个引擎的 Ok 判断。
                ResetAttempt(r);
                try
                {
                    switch (eng)
                    {
                        case "ai": Ai(text, r, c, c.FindAiProvider(eng)); break;
                        case "baidu": Baidu(text, r, c); break;
                        case "microsoft": Microsoft(text, r, c); break;
                        default:
                            if (eng.StartsWith("ai:", StringComparison.OrdinalIgnoreCase))
                                Ai(text, r, c, c.FindAiProvider(eng));
                            else
                                Transmart(text, r, c);
                            break;
                    }
                    if (r.Ok)
                    {
                        r.Engine = eng;
                        r.Error = null;
                        if (eng != requested)
                        {
                            r.FallbackNotice = requestedConfigured
                                ? "首选引擎不可用，已自动切换到" + EngineDisplay(eng, c)
                                : MissingConfigNotice(requested, eng, c);
                        }
                        break;
                    }
                }
                catch (Exception ex) { r.Error = Http.DescribeError(ex); }
            }

            // 单词时并上词典释义与音标（不影响主译文成败）
            if (c.DictEnhance && TextPrep.IsSingleWord(text))
            {
                try { Dictionary(text, r, c); } catch { }
            }

            if (!r.Ok && string.IsNullOrEmpty(r.Error)) r.Error = "所有翻译引擎均未返回结果";
            if (!r.Ok && !requestedConfigured)
                r.FallbackNotice = MissingConfigNotice(requested, null, c);
            r.ElapsedMs = (int)sw.ElapsedMilliseconds;
            return r;
        }

        private static void ResetAttempt(TransResult r)
        {
            r.Text = "";
            r.Engine = "";
            r.SrcLang = "";
            r.PhoneticUk = null;
            r.PhoneticUs = null;
            r.Dict.Clear();
            r.Error = null;
        }

        public static bool IsEngineConfigured(string engine, Config c)
        {
            if (engine == "baidu")
                return !string.IsNullOrWhiteSpace(c.BaiduAppId) && !string.IsNullOrWhiteSpace(c.BaiduKey);
            if (engine == "microsoft") return true;
            if (engine == "ai" || (engine ?? "").StartsWith("ai:", StringComparison.OrdinalIgnoreCase))
            {
                var provider = c.FindAiProvider(engine);
                return provider != null && provider.Enabled &&
                       !string.IsNullOrWhiteSpace(provider.Key) &&
                       !string.IsNullOrWhiteSpace(provider.BaseUrl) &&
                       !string.IsNullOrWhiteSpace(provider.Model);
            }
            return string.IsNullOrWhiteSpace(engine);
        }

        private static string MissingConfigNotice(string engine, string actual, Config c = null)
        {
            string name = EngineDisplay(engine, c);
            if (string.IsNullOrEmpty(actual)) return name + "未配置，当前未使用该引擎";
            return name + "未配置，已自动切换到" + EngineDisplay(actual, c);
        }

        private static List<string> BuildChain(Config c)
        {
            var list = new List<string>();
            if (IsEngineConfigured(c.Engine, c)) list.Add(NormalizeEngineKey(c.Engine, c));

            if (!list.Contains("microsoft")) list.Add("microsoft");      // 免密钥主力，永远兜底
            if (!list.Contains("baidu") && IsEngineConfigured("baidu", c)) list.Add("baidu");
            foreach (var engine in GetConfiguredEngineKeys(c))
                if (!list.Contains(engine)) list.Add(engine);
            return list;
        }

        /// <summary>返回当前已启用且配置完整的引擎标识；微软翻译始终可用。</summary>
        public static List<string> GetConfiguredEngineKeys(Config c)
        {
            var list = new List<string> { "microsoft" };
            if (IsEngineConfigured("baidu", c)) list.Add("baidu");
            c.NormalizeAiProviders();
            foreach (var provider in c.AiProviders)
            {
                var key = Config.AiEngineKey(provider);
                if (IsEngineConfigured(key, c)) list.Add(key);
            }
            return list;
        }

        /// <summary>对指定引擎执行一次翻译，不自动回退。</summary>
        public static TransResult TranslateWithEngine(string raw, Config c, string engine)
        {
            return Translate(raw, c, false, engine);
        }

        public static string EngineDisplay(string engine, Config c = null)
        {
            if (engine == "baidu") return "百度翻译";
            if (engine == "microsoft") return "微软翻译";
            if (engine == "transmart") return "腾讯翻译（已停运）";
            if (engine == "ai" || (engine ?? "").StartsWith("ai:", StringComparison.OrdinalIgnoreCase))
            {
                var provider = c == null ? null : c.FindAiProvider(engine);
                return provider == null || string.IsNullOrWhiteSpace(provider.Name) ? "AI 精翻" : provider.Name;
            }
            return string.IsNullOrWhiteSpace(engine) ? "未知引擎" : engine;
        }

        private static string NormalizeEngineKey(string engine, Config c)
        {
            if (!string.Equals(engine, "ai", StringComparison.OrdinalIgnoreCase)) return engine;
            return Config.AiEngineKey(c.FindAiProvider(engine));
        }

        // ================== 腾讯交互翻译（2026 年已停运，保留仅用于兼容旧配置与历史） ==================
        private static void Transmart(string text, TransResult r, Config c)
        {
            var lines = text.Split('\n');
            var arr = new List<object>();
            foreach (var l in lines) arr.Add(l);

            var payload = Json.Stringify(new Dictionary<string, object> {
                { "header", new Dictionary<string,object>{
                    { "fn", "auto_translation" },
                    { "client_key", "browser-chrome-126.0.0-Windows 10-" + DateTime.Now.Ticks % 100000 + "-0" } } },
                { "type", "plain" },
                { "model_category", "normal" },
                { "source", new Dictionary<string,object>{ { "lang", "auto" }, { "text_list", arr } } },
                { "target", new Dictionary<string,object>{ { "lang", r.TgtLang } } }
            });

            var resp = Http.PostJson("https://transmart.qq.com/api/imt", payload, c.TimeoutMs,
                                     null, false, "https://transmart.qq.com/zh-CN/index");
            var node = Json.Parse(resp);

            if (Json.Str(node, "header.ret_code") != "succ")
                throw new Exception("transmart: " + (Json.Str(node, "header.message") ?? "返回异常"));

            var outs = Json.List(node, "auto_translation");
            if (outs == null || outs.Count == 0) throw new Exception("transmart 未返回译文");

            var sb = new StringBuilder();
            foreach (var o in outs) sb.AppendLine(Convert.ToString(o));
            r.Text = sb.ToString().TrimEnd();
            r.SrcLang = Json.Str(node, "src_lang") ?? "auto";
        }

        // ================== 微软必应翻译（免密钥） ==================
        // 复用必应网页翻译的免鉴权令牌：抓取翻译页里的 IG / token / key，令牌约 1 小时有效，本地缓存复用。
        private static readonly object _msLock = new object();
        private static string _msHost = "cn.bing.com", _msIg = "", _msIid = "translator.5023", _msKey, _msToken;
        private static DateTime _msExpiry = DateTime.MinValue;

        private static void EnsureBingToken(int timeoutMs, bool force)
        {
            lock (_msLock)
            {
                if (!force && !string.IsNullOrEmpty(_msToken) && DateTime.UtcNow < _msExpiry) return;

                string finalUrl;
                var page = Http.GetWithFinalUrl("https://cn.bing.com/translator", timeoutMs, out finalUrl);
                try { _msHost = new Uri(finalUrl).Host; } catch { _msHost = "cn.bing.com"; }

                var ah = Regex.Match(page, "params_AbusePreventionHelper\\s*=\\s*\\[(\\d+),\"([^\"]+)\",(\\d+)\\]");
                if (!ah.Success) throw new Exception("必应令牌获取失败");

                var ig = Regex.Match(page, "IG:\"([0-9A-Fa-f]+)\"");
                var iid = Regex.Match(page, "data-iid=\"([^\"]+)\"");
                _msIg = ig.Success ? ig.Groups[1].Value : "";
                _msIid = iid.Success ? iid.Groups[1].Value : "translator.5023";
                _msKey = ah.Groups[1].Value;
                _msToken = ah.Groups[2].Value;

                long interval;
                if (!long.TryParse(ah.Groups[3].Value, out interval) || interval <= 0) interval = 3600000;
                // 预留 5 分钟余量，避免临界过期。
                _msExpiry = DateTime.UtcNow.AddMilliseconds(Math.Max(60000, interval - 300000));
            }
        }

        /// <summary>把内部语言代码转换成必应/微软的写法。</summary>
        private static string MicrosoftLang(string code)
        {
            if (code == "zh") return "zh-Hans";
            if (code == "zh-TW") return "zh-Hant";
            return code;
        }

        private static string BingTranslateOnce(string text, string to, int timeoutMs)
        {
            var body = "&fromLang=auto-detect&text=" + Http.UrlEncode(text)
                     + "&to=" + Http.UrlEncode(to)
                     + "&token=" + Http.UrlEncode(_msToken) + "&key=" + _msKey;
            var url = "https://" + _msHost + "/ttranslatev3?isVertical=1&IG=" + _msIg + "&IID=" + _msIid;
            return Http.Post(url, Encoding.UTF8.GetBytes(body), "application/x-www-form-urlencoded",
                             timeoutMs, null, false, "https://" + _msHost + "/translator");
        }

        private static void Microsoft(string text, TransResult r, Config c)
        {
            int t = Math.Max(c.TimeoutMs, 8000);
            var to = MicrosoftLang(r.TgtLang);

            EnsureBingToken(t, false);
            var resp = BingTranslateOnce(text, to, t);
            var node = Json.Parse(resp);
            // 令牌过期或校验失败时返回对象（含 statusCode），成功时是数组；此时强制刷新令牌重试一次。
            if (!(node is IList))
            {
                EnsureBingToken(t, true);
                resp = BingTranslateOnce(text, to, t);
                node = Json.Parse(resp);
            }

            var list = node as IList;
            if (list == null || list.Count == 0)
            {
                var code = Json.Str(node, "statusCode");
                throw new Exception("必应翻译失败" + (string.IsNullOrEmpty(code) ? "" : " " + code));
            }

            r.Text = Convert.ToString(Json.Get(list[0], "translations.0.text"));
            if (string.IsNullOrWhiteSpace(r.Text)) throw new Exception("必应未返回译文");
            r.SrcLang = Json.Str(node, "0.detectedLanguage.language") ?? "auto";
        }

        // ================== 词典增强：音标 + 分词性释义 ==================
        private static void Dictionary(string word, TransResult r, Config c)
        {
            int t = Math.Min(c.TimeoutMs, 4000);

            // 1) 88 邮箱：带英美双音标，且释义按词性分组
            try
            {
                var resp = Http.Get("https://mail.88.com/api/x/wcw/wordMean?word=" + Http.UrlEncode(word), t);
                var node = Json.Parse(resp);

                var ph = Json.List(node, "var.phonetics");
                if (ph != null)
                    foreach (var item in ph)
                    {
                        var type = Json.Str(item, "t");
                        var val = Json.Str(item, "p");
                        if (string.IsNullOrEmpty(val)) continue;
                        if (type == "uk" || type == "en") r.PhoneticUk = val;
                        else if (type == "us") r.PhoneticUs = val;
                    }

                var means = Json.List(node, "var.means");
                if (means != null)
                    foreach (var item in means)
                    {
                        var v = Json.Str(item, "v");
                        if (string.IsNullOrWhiteSpace(v)) continue;
                        r.Dict.Add(new DictEntry { Pos = Json.Str(item, "c"), Mean = v });
                    }
            }
            catch { }

            if (r.Dict.Count > 0) return;

            // 2) 百度 sug 兜底
            try
            {
                var resp = Http.Post("https://fanyi.baidu.com/sug",
                    Encoding.UTF8.GetBytes("kw=" + Http.UrlEncode(word)),
                    "application/x-www-form-urlencoded", t);
                var data = Json.List(Json.Parse(resp), "data");
                if (data != null)
                    foreach (var item in data)
                    {
                        if (!string.Equals(Json.Str(item, "k"), word, StringComparison.OrdinalIgnoreCase)) continue;
                        var v = Json.Str(item, "v");
                        if (!string.IsNullOrWhiteSpace(v)) r.Dict.Add(new DictEntry { Mean = v });
                        break;
                    }
            }
            catch { }

            if (r.Dict.Count > 0) return;

            // 3) 有道 suggest 兜底
            try
            {
                var resp = Http.Get("https://dict.youdao.com/suggest?num=1&ver=3.0&doctype=json&cache=false&le=en&q="
                                    + Http.UrlEncode(word), t);
                var ex = Json.Str(Json.Parse(resp), "data.entries.0.explain");
                if (!string.IsNullOrWhiteSpace(ex)) r.Dict.Add(new DictEntry { Mean = ex });
            }
            catch { }
        }

        // ================== AI 精翻（任意 OpenAI 兼容接口） ==================
        private static void Ai(string text, TransResult r, Config c, AiProviderConfig provider)
        {
            if (provider == null) throw new Exception("AI 配置不存在");
            var langName = Lang.DisplayName(r.TgtLang);
            var sys = (provider.Prompt ?? "").Replace("{target}", langName);
            if (string.IsNullOrWhiteSpace(sys)) sys = "把文本翻译为" + langName + "，只输出译文。";

            var payload = Json.Stringify(new Dictionary<string, object> {
                { "model", provider.Model },
                { "temperature", 0.2 },
                { "messages", new List<object> {
                    new Dictionary<string,object>{ {"role","system"}, {"content", sys} },
                    new Dictionary<string,object>{ {"role","user"},   {"content", text} } } }
            });

            var url = (provider.BaseUrl ?? "").TrimEnd('/');
            if (!url.EndsWith("/chat/completions")) url += "/chat/completions";

            var h = new WebHeaderCollection();
            h["Authorization"] = "Bearer " + provider.Key;

            // AI 端点可能在境外，这里允许走系统代理
            var resp = Http.PostJson(url, payload, Math.Max(c.TimeoutMs, 30000), h, true);
            var content = Json.Str(Json.Parse(resp), "choices.0.message.content");
            if (string.IsNullOrWhiteSpace(content)) throw new Exception("AI 未返回内容");

            r.Text = content.Trim();
            r.SrcLang = "auto";
        }

        // ================== 百度翻译开放平台 ==================
        private static void Baidu(string text, TransResult r, Config c)
        {
            var salt = new Random().Next(32768, 65536).ToString();
            var sign = Md5(c.BaiduAppId + text + salt + c.BaiduKey);

            var from = "auto";
            var to = r.TgtLang == "zh" ? "zh" : r.TgtLang;

            var body = "appid=" + Http.UrlEncode(c.BaiduAppId) + "&q=" + Http.UrlEncode(text)
                     + "&from=" + from + "&to=" + Http.UrlEncode(to)
                     + "&salt=" + salt + "&sign=" + sign;

            var resp = Http.Post("https://fanyi-api.baidu.com/api/trans/vip/translate",
                Encoding.UTF8.GetBytes(body), "application/x-www-form-urlencoded", c.TimeoutMs);

            var node = Json.Parse(resp);
            var err = Json.Str(node, "error_code");
            if (!string.IsNullOrEmpty(err) && err != "52000")
                throw new Exception("百度 " + err + ": " + (Json.Str(node, "error_msg") ?? ""));

            var list = Json.List(node, "trans_result");
            if (list == null || list.Count == 0) throw new Exception("百度未返回译文");

            var sb = new StringBuilder();
            foreach (var item in list) sb.AppendLine(Json.Str(item, "dst"));
            r.Text = sb.ToString().TrimEnd();
            r.SrcLang = Json.Str(node, "from") ?? "auto";
        }

        private static string Md5(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                foreach (var b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
