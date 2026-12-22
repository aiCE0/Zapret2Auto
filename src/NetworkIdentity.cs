using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Zapret2Auto
{
    /// <summary>Short, stable fingerprint of the current network (adapters + default IPv4 gateways).</summary>
    internal static class NetworkIdentity
    {
        public static NetworkInfo Current()
        {
            List<string> parts = new List<string>();
            List<string> names = new List<string>();
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props;
                    try { props = nic.GetIPProperties(); } catch { continue; }
                    List<string> gws = new List<string>();
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any))
                        {
                            gws.Add(gw.Address.ToString());
                        }
                    }
                    if (gws.Count == 0) continue;
                    gws.Sort(StringComparer.Ordinal);
                    parts.Add(nic.Name + "|" + nic.Description + "|" + String.Join(",", gws.ToArray()));
                    names.Add(nic.Name + " · " + gws[0]);
                }
            }
            catch
            {
                // fall through to the offline fingerprint
            }
            if (parts.Count == 0)
            {
                return new NetworkInfo { Key = "offline", DisplayName = "сеть не определена" };
            }
            parts.Sort(StringComparer.Ordinal);
            names.Sort(StringComparer.Ordinal);
            string raw = String.Join("||", parts.ToArray());
            string key;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 10; i++) sb.Append(hash[i].ToString("x2"));
                key = sb.ToString();
            }
            string display = String.Join(" / ", names.ToArray());
            if (display.Length > 48) display = display.Substring(0, 47) + "…";
            return new NetworkInfo { Key = key, DisplayName = display };
        }
    }
}
