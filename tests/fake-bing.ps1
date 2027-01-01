# A stand-in for Bing on this PC, so the tests need no internet. Used by the other tests.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Imaging; using System.IO; using System.Net; using System.Text; using System.Threading;
public class FakeBing
{
    public const string Url = "http://127.0.0.1:47824";
    public volatile string Id = "OHR.One_EN-US1", Title = "First photo";
    public volatile bool Fail, NoUhd;
    public volatile string UrlBase;
    public List<string> Requests = new List<string>();
    private HttpListener _http = new HttpListener();
    public FakeBing()
    {
        _http.Prefixes.Add(Url + "/"); _http.Start();
        new Thread(Work) { IsBackground = true }.Start();
    }
    public int Count { get { lock (Requests) return Requests.Count; } }
    public string Last { get { lock (Requests) return Requests.Count == 0 ? "" : Requests[Requests.Count - 1]; } }
    public void Stop() { _http.Close(); }
    private void Work()
    {
        while (true)
        {
            HttpListenerContext c;
            try { c = _http.GetContext(); } catch { return; }
            try
            {
                string what = c.Request.RawUrl;
                lock (Requests) Requests.Add(what);
                byte[] body = new byte[0];
                if (Fail) c.Response.StatusCode = 500;
                else if (what.StartsWith("/HPImageArchive"))
                    body = Encoding.UTF8.GetBytes("{\"images\":[{\"startdate\":\"20200102\",\"fullstartdate\":\"202001020800\",\"urlbase\":\"" + (string.IsNullOrEmpty(UrlBase) ? "/th?id=" + Id : UrlBase) + "\",\"title\":\"" + Title + "\",\"copyright\":\"A hill, Somewhere (\u00a9 Some One/Agency)\"}]}");
                else if (NoUhd && what.Contains("_UHD")) c.Response.StatusCode = 404;
                else
                    using (var b = new Bitmap(320, 180)) using (var g = Graphics.FromImage(b)) using (var m = new MemoryStream())
                    {
                        g.Clear(Color.FromArgb(255, Color.FromArgb(Id.GetHashCode()))); b.Save(m, ImageFormat.Jpeg); body = m.ToArray();
                    }
                c.Response.ContentLength64 = body.Length;
                c.Response.OutputStream.Write(body, 0, body.Length);
                c.Response.Close();
            }
            catch { }
        }
    }
}
'@
