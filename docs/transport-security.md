# TLS and secret transport

FSC Storage requires HTTPS for every request, including the UI, login, token exchange,
file transfer, and health probes. Plain HTTP receives `400 HttpsRequired` before
authentication or application processing. It is not redirected: replaying a request
cannot undo disclosure of a password or token already sent over HTTP.

## Direct HTTPS

Configure a Kestrel HTTPS endpoint with a certificate valid for the service hostname:

```json
{
  "Kestrel": {
    "Endpoints": {
      "Http": { "Url": "http://127.0.0.1:5770" },
      "Https": {
        "Url": "https://0.0.0.0:5771",
        "Certificate": { "Path": "/etc/fscstorage/server.pfx" }
      }
    }
  }
}
```

Use a Windows certificate path on Windows. Supply the PFX password through the service
secret configuration, for example `Kestrel__Endpoints__Https__Certificate__Password`,
instead of committing it to configuration. Restrict certificate, configuration, and
service environment files to administrators and the service account. The installer
supports an existing PFX or a self-signed certificate and enables HTTPS on port 5771.
The MSI/helper bridge still supplies certificate passwords as process arguments.
Their lifetime is limited to the elevated installer process, but a local process
with sufficient inspection rights can observe them. Use an administrator-only
installation session. MSI secret properties and the deferred command are hidden
from installer logging; this is not process-argument encryption. Appsettings and
generated PFX files receive protected ACLs allowing the installing identity, SYSTEM,
Administrators, and read access for the selected service account.

For local development, trust the .NET development certificate (`dotnet dev-certs https
--trust`) and open `https://localhost:5771`. Development also requires HTTPS.

On upgrade, move a legacy `admin.conf` beside the binaries to the configured data directory if the service account cannot move the file. Restrict access to the service account and administrators before restarting. Keep a single copy in the active installation. Back up the Data Protection key ring with the database and stored files.

## TLS reverse proxy

The default listener is `http://127.0.0.1:5770`, accessible only on the local machine.
Both Linux and Windows installations need either direct HTTPS configuration or a TLS
reverse proxy before clients can use the service. The installer option "Local backend
for HTTPS proxy" selects this configuration; it does not enable plaintext client access.

Forwarded headers are accepted only when enabled and only from explicitly listed
`ForwardedHeaders:KnownProxies`. The shipped list contains `127.0.0.1` and `::1`.
When using a remote proxy, replace these with its exact IP addresses and restrict the
backend listener/firewall to those proxies. An enabled configuration with no trusted
proxy addresses is rejected. Configure the proxy to overwrite client-supplied headers.
An Nginx TLS listener can forward as follows:

```nginx
location / {
    proxy_pass http://127.0.0.1:5770;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

Expose this location only from the proxy's HTTPS listener, configure its certificate,
and reject plaintext requests at the public HTTP listener. Do not forward an incoming
`X-Forwarded-Proto` value without overwriting it. Forwarded scheme handling trusts one
proxy hop. Keep plaintext backend traffic on loopback or an otherwise protected link.

## CLI and SMTP

Both CLIs require an `https://` service URL and use normal operating system certificate
validation. The admin CLI defaults to `https://localhost:5771`. URLs containing user
credentials, query parameters, or fragments are rejected. Automatic redirects are
disabled so API keys, cookies, and login bodies are not replayed to another endpoint.
Configure the final service URL, including any path prefix, directly.

The admin CLI signs in with the `Name` and `Password` from its private `admin.conf`,
or with `FSC_ADMIN_LOGIN` and `FSC_ADMIN_PASSWORD`. If both environment values are
provided, the configuration file is optional. API tokens are not exchanged for browser
sessions. A second-factor challenge uses hidden console input or
`FSC_ADMIN_TWO_FACTOR_CODE`; add `--use-recovery-code` to submit a recovery code.
Passwords and verification codes have no command-line argument. After changing the
bootstrap user's password, update the private configuration or supply its current
password through the service user's protected environment. Authentication failures
do not echo the server response body.

For a private CA or a self-signed installer certificate, verify the certificate or CA
fingerprint through a trusted channel and install the appropriate trust certificate in
the client account's trust store on Windows or Linux. The certificate must also match
the hostname and remain valid. The file CLI can alternatively pin the exact certificate
using `serverCertificateSha256` in its JSON configuration. The pin replaces chain trust
for that certificate and retains hostname and validity checks.

The tenant page can download a server-generated `client.conf` for an active API key.
Use the download icon next to the key. For an existing key, enter the full token when
prompted. Treat the downloaded file as a credential and restrict access to it.
For a self-signed deployment, set `ClientConfiguration__ServiceUrl` to the HTTPS
base URL users open and `ClientConfiguration__ServerCertificateSha256` to the SHA-256
fingerprint of that endpoint's certificate. The server includes the pin only for
downloads requested through the configured base URL. Update the pin on certificate rotation.

SMTP verification messages require STARTTLS (`Authentication:Smtp:EnableSsl=true`).
Sending fails if TLS is disabled or the SMTP server cannot negotiate STARTTLS. Supply
the SMTP password through protected service configuration such as
`Authentication__Smtp__Password`. Keep credentials out of URLs, source control, and logs.
