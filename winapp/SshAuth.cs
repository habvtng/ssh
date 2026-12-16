// Dựng ConnectionInfo (SSH.NET) từ HostInfo — dùng chung cho SFTP và terminal.
using System;
using Renci.SshNet;

namespace TreSSH
{
    public static class SshAuth
    {
        /// Mật khẩu hoặc private key (có/không passphrase), theo cấu hình của host.
        public static ConnectionInfo Build(HostInfo h)
        {
            AuthenticationMethod auth;
            if (h.AuthType == "key")
            {
                var pass = Secret.Unprotect(h.PassphraseEnc);
                var key = string.IsNullOrEmpty(pass)
                    ? new PrivateKeyFile(h.KeyPath)
                    : new PrivateKeyFile(h.KeyPath, pass);
                auth = new PrivateKeyAuthenticationMethod(h.Username, key);
            }
            else
            {
                auth = new PasswordAuthenticationMethod(h.Username, Secret.Unprotect(h.PasswordEnc));
            }
            return new ConnectionInfo(h.Host, h.Port <= 0 ? 22 : h.Port, h.Username, auth);
        }
    }
}
