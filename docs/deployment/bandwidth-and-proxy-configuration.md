# Bandwidth enforcement and reverse proxies

The upload budget covers HTTP request-body bytes, including multipart framing. The download budget covers response-body bytes produced by the application. Limits are shared by transfers in one application process. Multiple processes each have their own budget; this does not establish a cluster-wide limit.

Application body accounting is distinct from socket or physical wire throughput. Kestrel, TLS, HTTP/2 flow control, operating-system sockets and proxies can hold already-buffered bytes. A speed change affects subsequent application operations; bytes already handed to those layers cannot be recalled. Deterministic scheduler tests verify byte budgets separately from empirical client throughput.

For a streaming Nginx deployment, configure the HTTPS file-transfer location along these lines, alongside the trusted forwarding configuration in [TLS and secret transport](../transport-security.md):

```nginx
location /api/ {
    proxy_pass http://127.0.0.1:5770;
    proxy_http_version 1.1;
    proxy_request_buffering off;
    proxy_buffering off;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
    # Coordinate this value with application request and multipart part limits.
    client_max_body_size 130m;
}
```

Disable request buffering on every intermediate proxy. Otherwise a proxy can receive and spool an entire upload before the application admits it. The application still bounds its own consumption, but cannot enforce the rate at the client-facing proxy connection. Enabling HTTP/1.1 upstream, as in this example, avoids implicit buffering of client chunked bodies. Disable response buffering when downstream backpressure and client-observed pacing are required. Configure proxy timeouts to allow the largest supported transfer at the lowest supported rate, and apply appropriate connection/slow-client policies.

The sample request cap is illustrative: standard uploads retain their own file-size limit, while resumable uploads use independently bounded part requests. A deployment supporting larger configured parts must coordinate its proxy cap with those limits. Do not raise application limits merely to match an overly permissive proxy.

For IIS/ARR, gateways and load balancers, verify their equivalent request-body buffering, response buffering, size caps, idle timeouts and forwarding trust settings using the actual deployed versions. IIS/ARR and load-balancer products were not exercised. The later portable Windows Nginx fixture verified a specific HTTPS frontend-to-verified-HTTPS-upstream streaming profile; see the [network evidence](../testing/evidence/transfer-proxy-20261202.json). That does not verify this illustrative HTTP-upstream configuration, Linux Nginx or another proxy product.

After a process restart, previous connections no longer exist and active transfer counters begin at zero. Persisted settings must reload before admitting transfers. This differs from live settings changes, which must preserve existing leases and scheduler state.

Windows and Linux deployments require the same buffering and accounting policy. Linux cross-publishing on Windows does not verify Linux execution, filesystem permissions, service startup or native library loading. Installer build success does not verify clean installation, upgrade, service restart or uninstall.

Nginx directive behavior is documented in the [official proxy module reference](https://nginx.org/en/docs/http/ngx_http_proxy_module.html#proxy_request_buffering).
