using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DailyReader
{
    public sealed class Reading
    {
        public string Day { get; set; }
        public string Heading { get; set; }
        public string Scripture { get; set; }
        public string Commentary { get; set; }
        public List<Citation> Citations { get; set; }
    }

    public sealed class Citation
    {
        public string Label { get; set; }
        public string Url { get; set; }
    }

    internal sealed class Article
    {
        public string Title;
        public readonly List<Picture> Pictures = new List<Picture>();
    }

    internal sealed class Picture
    {
        public Uri Url;
        public string Caption;
        public string Description;
    }

    internal static class LocalData
    {
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyReader");

        public static T Load<T>(string name) where T : class
        {
            try { return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(Path.Combine(Folder, name))); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public static void Save<T>(string name, T value)
        {
            Directory.CreateDirectory(Folder);
            var destination = Path.Combine(Folder, name);
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(value));
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally { File.Delete(temporary); }
        }
    }

    internal static class Library
    {
        public static readonly Uri Home = new Uri("https://wol.jw.org/en/wol/h/r1/lp-e");
        private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DailyReaderWindows/1.0");
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
            return client;
        }

        public static string Key(DateTime day) { return day.ToString("yyyy-MM-dd", English); }
        public static string Heading(DateTime day) { return day.ToString("dddd, MMMM d", English); }
        public static Uri Source(DateTime day) { return new Uri(Home + day.ToString("/yyyy/M/d", English)); }

        public static Uri Resolve(Uri from, string path)
        {
            Uri url;
            if (string.IsNullOrWhiteSpace(path) || !Uri.TryCreate(from, path, out url) ||
                url.Scheme != "https" || url.Host != Home.Host || !url.IsDefaultPort || url.UserInfo.Length != 0)
                return null;
            return url;
        }

        private static async Task<byte[]> Get(Uri url, bool image, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var limit = image ? 12000000 : 4000000;
                for (var redirects = 0; redirects <= 5 && url != null; redirects++)
                {
                    using (var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && response.Headers.Location != null)
                        {
                            url = Resolve(url, response.Headers.Location.OriginalString);
                            continue;
                        }
                        response.EnsureSuccessStatusCode();
                        var type = response.Content.Headers.ContentType;
                        if (type == null || !type.MediaType.StartsWith(image ? "image/" : "text/html", StringComparison.OrdinalIgnoreCase) ||
                            response.Content.Headers.ContentLength > limit)
                            throw new InvalidDataException("The library returned an unexpected response.");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new MemoryStream())
                        {
                            var buffer = new byte[16384];
                            int count;
                            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                            {
                                if (output.Length + count > limit) throw new InvalidDataException("The library response was too large.");
                                output.Write(buffer, 0, count);
                            }
                            return output.ToArray();
                        }
                    }
                }
                throw new InvalidDataException("The library redirected outside the expected site.");
            }
        }

        public static async Task<Reading> Today(DateTime day, CancellationToken token)
        {
            return ParseReading(Encoding.UTF8.GetString(await Get(Source(day), false, token).ConfigureAwait(false)), day);
        }

        public static async Task<Article> GetArticle(Uri source, CancellationToken token)
        {
            return ParseArticle(Encoding.UTF8.GetString(await Get(source, false, token).ConfigureAwait(false)), source);
        }

        public static Task<byte[]> GetPicture(Uri source, CancellationToken token) { return Get(source, true, token); }

        private static string Attribute(string tag, string name)
        {
            var match = Regex.Match(tag, @"\s" + name + @"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
            return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value) : "";
        }

        private static string Plain(string html)
        {
            var value = Regex.Replace(html, @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
            value = WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]*>", ""));
            return Regex.Replace(Regex.Replace(value, @"[\u200B-\u200D\uFEFF]", ""), @"\s+", " ").Trim();
        }

        private static MatchCollection Elements(string html, string tag)
        {
            return Regex.Matches(html, @"(<" + tag + @"\b[^>]*>)(.*?)</" + tag + @"\s*>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
        }

        internal static Reading ParseReading(string html, DateTime day)
        {
            var sections = Regex.Matches(html, @"<div\b[^>]*\bdata-date\s*=[^>]*>", RegexOptions.IgnoreCase);
            var key = Key(day);
            var heading = Heading(day);
            var found = false;
            for (var i = 0; i < sections.Count; i++)
            {
                var section = sections[i];
                var stamp = Attribute(section.Value, "data-date");
                if (stamp != key && !stamp.StartsWith(key + "T", StringComparison.Ordinal)) continue;
                var start = section.Index + section.Length;
                var end = i + 1 < sections.Count ? sections[i + 1].Index : html.Length;
                html = html.Substring(start, end - start);
                found = true;
                break;
            }
            if (sections.Count > 0 && !found) throw new InvalidDataException("Today's date was missing from the library page.");

            var header = Elements(html, "h2").Cast<Match>().FirstOrDefault(match => Plain(match.Groups[2].Value) == heading);
            if (header == null) throw new InvalidDataException("Today's heading was missing from the library page.");
            var body = html.Substring(header.Index + header.Length);
            var next = Regex.Match(body, @"<h2\b", RegexOptions.IgnoreCase);
            if (next.Success) body = body.Substring(0, next.Index);
            var scripture = "";
            var paragraphs = new List<string>();
            var citations = new List<Citation>();
            foreach (Match paragraph in Elements(body, "p"))
            {
                var classes = Regex.Split(Attribute(paragraph.Groups[1].Value, "class"), @"\s+");
                var content = paragraph.Groups[2].Value;
                if (classes.Contains("themeScrp")) scripture = Plain(content);
                else if (scripture.Length > 0 && classes.Contains("sb"))
                {
                    var prose = Plain(content);
                    if (prose.Length > 0) paragraphs.Add(prose);
                    foreach (Match link in Elements(content, "a"))
                    {
                        var label = Plain(link.Groups[2].Value);
                        if (!Regex.IsMatch(label, @"^wp?\d{2}\b", RegexOptions.IgnoreCase)) continue;
                        var url = Resolve(Source(day), Attribute(link.Groups[1].Value, "href"));
                        if (url != null && (url.AbsolutePath.StartsWith("/en/wol/pc/") || url.AbsolutePath.StartsWith("/en/wol/d/")) &&
                            !citations.Any(citation => citation.Url == url.AbsoluteUri))
                            citations.Add(new Citation { Label = label, Url = url.AbsoluteUri });
                    }
                }
            }
            if (scripture.Length == 0 || paragraphs.Count == 0)
                throw new InvalidDataException("The library page did not have a complete reading.");
            return new Reading { Day = key, Heading = heading, Scripture = scripture,
                Commentary = string.Join("\n\n", paragraphs), Citations = citations };
        }

        internal static Article ParseArticle(string html, Uri source)
        {
            var body = Elements(html, "article").Cast<Match>()
                .FirstOrDefault(match => Attribute(match.Groups[1].Value, "id") == "article");
            if (body == null) throw new InvalidDataException("The cited article could not be read.");
            var title = Elements(body.Value, "h1").Cast<Match>().FirstOrDefault();
            var result = new Article { Title = title == null ? "" : Plain(title.Groups[2].Value) };
            var seen = new HashSet<Uri>();
            foreach (Match figure in Elements(body.Value, "figure"))
            {
                var caption = Elements(figure.Value, "figcaption").Cast<Match>().FirstOrDefault();
                foreach (Match image in Regex.Matches(figure.Value, @"<img\b[^>]*>", RegexOptions.IgnoreCase))
                {
                    var path = Attribute(image.Value, "data-src");
                    if (path.Length == 0) path = Attribute(image.Value, "src");
                    var url = Resolve(source, path);
                    if (url == null || !url.AbsolutePath.StartsWith("/en/wol/mp/") || !seen.Add(url)) continue;
                    result.Pictures.Add(new Picture { Url = url, Caption = caption == null ? "" : Plain(caption.Groups[2].Value),
                        Description = Attribute(image.Value, "alt") });
                }
            }
            return result;
        }
    }
}
