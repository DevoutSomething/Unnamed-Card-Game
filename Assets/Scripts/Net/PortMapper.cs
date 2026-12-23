using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Xml;

namespace Game.Net
{
    /// <summary>
    /// Gets a hosted game reachable from the internet without anyone touching
    /// router settings: asks the home router (UPnP Internet Gateway Device) to
    /// forward the game's TCP port to this PC, and learns the router's public
    /// address — which is what the invite code is made from.
    ///
    /// Everything runs on a background thread; the main thread polls Snapshot()
    /// (Version ticks on every change). The mapping is leased, renewed while the
    /// room is open, and removed again on Dispose.
    ///
    /// Not every router allows this (UPnP switched off, or the internet provider
    /// shares one public address between customers — "CGNAT"); the Detail text
    /// then says what still works: a manual port-forward, or a VPN like Tailscale.
    ///
    /// LookUpPublicAddress() is the one call that leaves the local network (to
    /// api.ipify.org) — only ever on an explicit click, for hosts whose router
    /// wouldn't say.
    /// </summary>
    public sealed class PortMapper : IDisposable
    {
        public enum Stage { Working, Open, Failed }

        public struct Status
        {
            public Stage Stage;
            public IPAddress ExternalAddress;   // null = unknown
            public string Detail;               // one or two sentences for the room screen
            public bool LookupRunning;
            public int Version;
        }

        // ---- knobs (easily changeable) ----
        private const int DiscoverMs = 2500;
        private const int HttpTimeoutMs = 4000;
        private const int LeaseSeconds = 7200;   // renewed every half lease while open
        private const string PublicAddressService = "https://api.ipify.org";
        // Same service without TLS: tried only if the HTTPS one fails, because the
        // game's runtime can fail a TLS handshake (certificates, an old stack) on a
        // PC whose browser reaches the very same address fine.
        private const string PublicAddressFallback = "http://api.ipify.org";

        private static readonly string[] SearchTargets =
        {
            "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
            "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
            "urn:schemas-upnp-org:service:WANIPConnection:1",
            "urn:schemas-upnp-org:service:WANIPConnection:2",
            "urn:schemas-upnp-org:service:WANPPPConnection:1",
        };

        private readonly int _port;
        private readonly string _description;
        private readonly object _lock = new object();
        private Status _status;
        private volatile bool _disposed;

        // The service that accepted the mapping, so it can be renewed and removed.
        private string _controlUrl, _serviceType;
        private IPAddress _localAddress;
        private int _leaseUsed;

        public PortMapper(int port, string description)
        {
            _port = port;
            _description = description;
            _status = new Status { Stage = Stage.Working, Detail = "Setting up your router for internet play..." };
            new Thread(Run) { IsBackground = true, Name = "PortMapper" }.Start();
        }

        public Status Snapshot()
        {
            lock (_lock) return _status;
        }

        private void Set(Stage stage, string detail, IPAddress external = null)
        {
            lock (_lock)
            {
                _status.Stage = stage;
                _status.Detail = detail;
                if (external != null) _status.ExternalAddress = external;
                _status.Version++;
            }
        }

        // ------------------------------------------------------------------
        // The background run: discover → learn the public address → map → renew
        // ------------------------------------------------------------------

        private void Run()
        {
            try
            {
                var services = new List<(string control, string type)>();
                foreach (var location in DiscoverLocations(DiscoverMs))
                {
                    if (_disposed) return;
                    try { services.AddRange(ParseServices(HttpGet(location), location)); }
                    catch { /* one unreadable device: try the next */ }
                }
                if (services.Count == 0)
                {
                    Set(Stage.Failed, $"Automatic router setup isn't available — forward TCP port {_port} to this PC, or use Tailscale.");
                    return;
                }

                // A router can list several connections; use the one with a real public address.
                IPAddress external = null;
                foreach (var (control, type) in services.OrderBy(s => s.type.Contains("WANIP") ? 0 : 1))
                {
                    string answer;
                    try { answer = Soap(control, type, "GetExternalIPAddress", "", out _); }
                    catch { continue; }   // that connection didn't answer: try the next
                    if (IPAddress.TryParse(ParseSoapValue(answer, "NewExternalIPAddress") ?? "", out var ip) &&
                        !ip.Equals(IPAddress.Any))
                    {
                        external = ip;
                        _controlUrl = control;
                        _serviceType = type;
                        break;
                    }
                }
                if (_controlUrl == null)
                {
                    _controlUrl = services[0].control;
                    _serviceType = services[0].type;
                }
                if (external != null && IsPrivateOrShared(external))
                {
                    Set(Stage.Failed, "Your internet provider shares your address (CGNAT) — use Tailscale, or let your friend host.");
                    return;
                }

                _localAddress = LocalAddressToward(new Uri(_controlUrl).Host);
                string problem = TryMap(LeaseSeconds);
                if (problem != null)
                {
                    Set(Stage.Failed, problem, external);
                    return;
                }

                Set(Stage.Open, external != null
                    ? "Router set up automatically — friends on the internet can join with this code."
                    : "Router set up — click \"Find my public address\" to get your code.",
                    external);

                // Keep the lease alive for as long as the room is open.
                while (!_disposed && _leaseUsed > 0)
                {
                    for (int waited = 0; waited < _leaseUsed * 500 && !_disposed; waited += 250) Thread.Sleep(250);
                    if (!_disposed) TryMap(_leaseUsed);
                }
            }
            catch (Exception)
            {
                if (!_disposed)
                    Set(Stage.Failed, $"Automatic router setup failed — forward TCP port {_port} to this PC, or use Tailscale.");
            }
        }

        /// <summary>Adds (or renews) the mapping. Null on success, else what went wrong.</summary>
        private string TryMap(int lease)
        {
            string Args(int seconds) =>
                $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{_port}</NewExternalPort><NewProtocol>TCP</NewProtocol>" +
                $"<NewInternalPort>{_port}</NewInternalPort><NewInternalClient>{_localAddress}</NewInternalClient>" +
                $"<NewEnabled>1</NewEnabled><NewPortMappingDescription>{Escape(_description)}</NewPortMappingDescription>" +
                $"<NewLeaseDuration>{seconds}</NewLeaseDuration>";

            Soap(_controlUrl, _serviceType, "AddPortMapping", Args(lease), out int error);
            if (error == 725)   // OnlyPermanentLeasesSupported
            {
                lease = 0;
                Soap(_controlUrl, _serviceType, "AddPortMapping", Args(0), out error);
            }
            if (error == 718)   // ConflictInMappingEntry — maybe it's already ours (a previous session)
            {
                var entry = Soap(_controlUrl, _serviceType, "GetSpecificPortMappingEntry",
                    $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{_port}</NewExternalPort><NewProtocol>TCP</NewProtocol>", out _);
                if (ParseSoapValue(entry, "NewInternalClient") == _localAddress.ToString()) error = 0;
                else return $"Port {_port} is already forwarded to another device — change that, or use Tailscale.";
            }
            if (error != 0) return $"Your router refused automatic setup (error {error}) — forward TCP port {_port}, or use Tailscale.";

            _leaseUsed = lease;
            return null;
        }

        /// <summary>
        /// Asks a public "what's my address" service — only when the player
        /// clicks for it. Fills ExternalAddress if the router didn't.
        /// </summary>
        public void LookUpPublicAddress()
        {
            lock (_lock)
            {
                if (_status.LookupRunning) return;
                _status.LookupRunning = true;
                _status.Version++;
            }
            new Thread(() =>
            {
                IPAddress found = null;
                string error = null;
                foreach (string service in new[] { PublicAddressService, PublicAddressFallback })
                {
                    try
                    {
                        if (IPAddress.TryParse(HttpGet(service).Trim(), out found)) { error = null; break; }
                        error = "odd answer";
                    }
                    catch (Exception e) { error = ShortReason(e); }
                    found = null;
                }

                lock (_lock)
                {
                    _status.LookupRunning = false;
                    if (found != null && _status.ExternalAddress == null) _status.ExternalAddress = found;
                    // The reason stays short: the router line is one best-fit line, and
                    // a full exception message would shrink it to unreadable.
                    if (error != null)
                        _status.Detail = $"Couldn't find your public address ({error}) — check your internet connection.";
                    else if (_status.Stage != Stage.Open)
                        _status.Detail = $"Found your address — the code works once TCP port {_port} is forwarded to this PC.";
                    _status.Version++;
                }
            }) { IsBackground = true, Name = "PublicAddressLookup" }.Start();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_controlUrl == null || Snapshot().Stage != Stage.Open) return;   // nothing was mapped
            string control = _controlUrl, type = _serviceType;
            int port = _port;
            // Best effort, off the main thread: a router that's slow to answer must
            // never stall leaving the room. (A missed removal expires with its lease.)
            new Thread(() =>
            {
                try
                {
                    Soap(control, type, "DeletePortMapping",
                        $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{port}</NewExternalPort><NewProtocol>TCP</NewProtocol>", out _);
                }
                catch { /* gone already, or the router isn't listening */ }
            }) { IsBackground = true, Name = "PortMapper-Remove" }.Start();
        }

        // ------------------------------------------------------------------
        // Wire helpers (network)
        // ------------------------------------------------------------------

        private static List<string> DiscoverLocations(int waitMs)
        {
            var found = new List<string>();
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                udp.Client.ReceiveTimeout = 300;
                var group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                for (int round = 0; round < 2; round++)   // UDP can drop a search: ask twice
                    foreach (var st in SearchTargets)
                    {
                        byte[] request = Encoding.ASCII.GetBytes(
                            "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\n" +
                            $"MX: 2\r\nST: {st}\r\n\r\n");
                        udp.Send(request, request.Length, group);
                    }

                var until = DateTime.UtcNow.AddMilliseconds(waitMs);
                while (DateTime.UtcNow < until)
                {
                    try
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        string location = ParseSsdpLocation(Encoding.ASCII.GetString(udp.Receive(ref from)));
                        if (location != null && !found.Contains(location)) found.Add(location);
                    }
                    catch (SocketException) { /* a quiet slice: keep waiting until the deadline */ }
                }
            }
            return found;
        }

        /// <summary>A failed lookup in a word or two — "Timeout", "TrustFailure",
        /// "NameResolutionFailure" — enough to tell a dead connection from a TLS
        /// problem without a log.</summary>
        private static string ShortReason(Exception e)
        {
            if (e is WebException web) return web.Status.ToString();
            if (e is SocketException socket) return socket.SocketErrorCode.ToString();
            return e.GetType().Name;
        }

        private static string HttpGet(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = HttpTimeoutMs;
            request.ReadWriteTimeout = HttpTimeoutMs;
            request.Proxy = null;   // the router is on the LAN: never via a proxy
            using (var response = request.GetResponse())
                return ReadAll(response);
        }

        /// <summary>One UPnP SOAP action. Returns the response body (also for a
        /// fault); <paramref name="upnpError"/> = the UPnP error code, 0 if none.</summary>
        private static string Soap(string controlUrl, string serviceType, string action, string args, out int upnpError)
        {
            byte[] body = Encoding.UTF8.GetBytes(BuildSoapEnvelope(serviceType, action, args));
            var request = (HttpWebRequest)WebRequest.Create(controlUrl);
            request.Method = "POST";
            request.ContentType = "text/xml; charset=\"utf-8\"";
            request.Headers.Add("SOAPAction", $"\"{serviceType}#{action}\"");
            request.Timeout = HttpTimeoutMs;
            request.ReadWriteTimeout = HttpTimeoutMs;
            request.KeepAlive = false;
            request.Proxy = null;
            request.ContentLength = body.Length;
            using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);

            try
            {
                using (var response = request.GetResponse())
                {
                    upnpError = 0;
                    return ReadAll(response);
                }
            }
            catch (WebException e) when (e.Response != null)
            {
                string fault = ReadAll(e.Response);
                upnpError = ParseUpnpError(fault);
                if (upnpError == 0) upnpError = -1;   // an HTTP failure with no UPnP code still failed
                return fault;
            }
        }

        private static string ReadAll(WebResponse response)
        {
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        /// <summary>This PC's address on the route to the router — what the router should forward to.</summary>
        private static IPAddress LocalAddressToward(string host)
        {
            using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                probe.Connect(host, 1900);   // a UDP "connect" sends nothing; it only picks the route
                return ((IPEndPoint)probe.LocalEndPoint).Address;
            }
        }

        // ------------------------------------------------------------------
        // Parsing helpers (pure — exercised by the headless tests)
        // ------------------------------------------------------------------

        /// <summary>The LOCATION header of an SSDP answer, or null.</summary>
        public static string ParseSsdpLocation(string response)
        {
            if (string.IsNullOrEmpty(response)) return null;
            foreach (var line in response.Split('\n'))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                if (!line.Substring(0, colon).Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase)) continue;
                string value = line.Substring(colon + 1).Trim();
                return value.Length > 0 ? value : null;
            }
            return null;
        }

        /// <summary>Every WAN connection service in a device description, as
        /// (absolute control URL, service type).</summary>
        public static List<(string control, string type)> ParseServices(string descriptionXml, string location)
        {
            var result = new List<(string, string)>();
            var doc = new XmlDocument { XmlResolver = null };   // no external entities from a LAN device
            doc.LoadXml(descriptionXml);

            string urlBase = null;
            foreach (XmlNode node in doc.GetElementsByTagName("URLBase"))
                if (!string.IsNullOrWhiteSpace(node.InnerText)) urlBase = node.InnerText.Trim();
            var baseUri = new Uri(urlBase ?? location);

            foreach (XmlNode service in doc.GetElementsByTagName("service"))
            {
                string type = Child(service, "serviceType");
                string control = Child(service, "controlURL");
                if (type == null || control == null) continue;
                if (type.IndexOf("WANIPConnection", StringComparison.Ordinal) < 0 &&
                    type.IndexOf("WANPPPConnection", StringComparison.Ordinal) < 0) continue;
                result.Add((new Uri(baseUri, control).ToString(), type));
            }
            return result;
        }

        private static string Child(XmlNode node, string localName)
        {
            foreach (XmlNode child in node.ChildNodes)
                if (child.LocalName == localName) return child.InnerText.Trim();
            return null;
        }

        public static string BuildSoapEnvelope(string serviceType, string action, string args) =>
            "<?xml version=\"1.0\"?>\r\n" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
            $"<u:{action} xmlns:u=\"{serviceType}\">{args}</u:{action}>" +
            "</s:Body></s:Envelope>";

        /// <summary>The text of the first element with this (local) name, or null.</summary>
        public static string ParseSoapValue(string xml, string localName)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            try
            {
                var doc = new XmlDocument { XmlResolver = null };
                doc.LoadXml(xml);
                foreach (XmlNode node in doc.GetElementsByTagName("*"))
                    if (node.LocalName == localName) return node.InnerText.Trim();
            }
            catch (XmlException) { /* not XML: no value */ }
            return null;
        }

        public static int ParseUpnpError(string xml) =>
            int.TryParse(ParseSoapValue(xml, "errorCode"), out int code) ? code : 0;

        /// <summary>Addresses the internet can't reach directly: private LAN
        /// ranges, CGNAT (100.64/10), loopback, link-local.</summary>
        public static bool IsPrivateOrShared(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            if (b.Length != 4) return false;
            return b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }

        private static string Escape(string text) =>
            (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                        .Replace("\"", "&quot;").Replace("'", "&apos;");
    }
}
