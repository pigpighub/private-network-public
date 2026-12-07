using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;

namespace PrivateNetwork
{
    internal static class Controller
    {
        private sealed class Peer
        {
            public string hostname { get; set; }
            public string ipv4 { get; set; }
            public string cost { get; set; }
            internal string Address { get { return (ipv4 ?? "").Split('/')[0]; } }
            public override string ToString() { return hostname + "  " + Address; }
        }

        private sealed class ManagedHost
        {
            public string host_id { get; set; }
            public string mesh_name { get; set; }
            public string certificate_sha256 { get; set; }
        }

        private sealed class Registry
        {
            public List<ManagedHost> hosts { get; set; }
        }

        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        internal static async Task Open(Form window, MeshCore mesh, string password)
        {
            string launcher = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Moonlight", "Moonlight.exe");
            if (!File.Exists(launcher)) throw new FileNotFoundException("请解压完整的 Windows 控制端压缩包。");
            if (!mesh.Connected) throw new InvalidOperationException("请先登录组网服务器。");
            var peers = Json.Deserialize<List<Peer>>(await Task.Run(() => mesh.Peers())).Where(IsRemotePeer).ToArray();
            if (peers.Length == 0) throw new InvalidOperationException("组网中还没有发现在线电脑。");

            Peer selected;
            using (var dialog = new Form { Text = "选择被控电脑", Width = 420, Height = 300, StartPosition = FormStartPosition.CenterParent })
            using (var list = new ListBox { Dock = DockStyle.Fill })
            using (var start = new Button { Text = "打开", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK })
            {
                list.Items.AddRange(peers);
                list.SelectedIndex = 0;
                dialog.Controls.Add(list);
                dialog.Controls.Add(start);
                dialog.AcceptButton = start;
                if (dialog.ShowDialog(window) != DialogResult.OK) return;
                selected = (Peer)list.SelectedItem;
            }

            var profile = mesh.ReadProfile();
            if (profile != null && !String.IsNullOrEmpty(profile.token) && !String.IsNullOrEmpty(password))
            {
                var registry = Json.Deserialize<Registry>(await mesh.ManagedHosts(profile));
                var matches = registry.hosts.Where(host => host.mesh_name == selected.hostname).ToArray();
                if (matches.Length == 1 &&
                    await Task.Run(() => Pair(launcher, selected.Address, matches[0], profile.username, password)))
                {
                    Start(launcher, "");
                    return;
                }
            }
            Clipboard.SetText(selected.Address);
            MessageBox.Show(window, "已复制组网地址 " + selected.Address + "。在 Moonlight 点添加电脑并粘贴。", "连接电脑");
            Start(launcher, "");
        }

        private static bool IsRemotePeer(Peer peer)
        {
            IPAddress address;
            return !String.Equals(peer.cost, "Local", StringComparison.OrdinalIgnoreCase) &&
                IPAddress.TryParse(peer.Address, out address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
        }

        private static bool Pair(string launcher, string address, ManagedHost host, string username, string password)
        {
            var probe = (HttpWebRequest)WebRequest.Create("http://" + address + ":47989/serverinfo");
            probe.Proxy = null;
            probe.AllowAutoRedirect = false;
            probe.Timeout = 2500;
            var xml = new XmlDocument { XmlResolver = null };
            try
            {
                using (var response = probe.GetResponse())
                using (var reader = XmlReader.Create(response.GetResponseStream(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                    xml.Load(reader);
            }
            catch (WebException) { return false; }
            catch (XmlException) { return false; }
            var identity = xml.SelectSingleNode("/root/uniqueid");
            Guid liveId, expectedId;
            if (identity == null || !Guid.TryParse(identity.InnerText, out liveId) ||
                !Guid.TryParse(host.host_id, out expectedId) || liveId != expectedId) return false;
            var bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            string pin = (BitConverter.ToUInt32(bytes, 0) % 10000).ToString("D4");
            using (var pairing = Start(launcher, "pair " + address + " --pin " + pin))
            {
                for (int attempt = 0; attempt < 12 && !pairing.HasExited; attempt++)
                {
                    System.Threading.Thread.Sleep(500);
                    if (Approve(address, host.certificate_sha256, username, password, pin))
                        return pairing.WaitForExit(12000) && pairing.ExitCode == 0;
                }
                if (!pairing.HasExited) pairing.Kill();
                // Moonlight exits successfully when an already paired host is selected.
                return pairing.HasExited && pairing.ExitCode == 0;
            }
        }

        private static bool Approve(string address, string expected, string user, string password, string pin)
        {
            var request = (HttpWebRequest)WebRequest.Create("https://" + address + ":47990/api/pin");
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 1800;
            request.ReadWriteTimeout = 1800;
            request.Method = "POST";
            request.AllowAutoRedirect = false;
            request.ContentType = "application/json";
            request.Headers[HttpRequestHeader.Authorization] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
            request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
            {
                if (certificate == null) return false;
                using (var sha = SHA256.Create())
                    return String.Equals(expected, BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", ""), StringComparison.OrdinalIgnoreCase);
            };
            try
            {
                var body = Encoding.UTF8.GetBytes(Json.Serialize(new { pin = pin, name = "Private Network Windows" }));
                request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    var result = Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                    return result.ContainsKey("status") && String.Equals(Convert.ToString(result["status"]), "true", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (WebException) { return false; }
        }

        private static Process Start(string launcher, string arguments)
        {
            return Process.Start(new ProcessStartInfo(launcher, arguments) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(launcher)
            });
        }
    }
}
