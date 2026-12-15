package dev.storivara.capacitornative;

import android.net.Uri;
import android.net.http.SslCertificate;
import android.net.http.SslError;
import android.webkit.SslErrorHandler;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebView;
import com.getcapacitor.Bridge;
import com.getcapacitor.BridgeWebViewClient;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.security.cert.X509Certificate;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.atomic.AtomicBoolean;

/** Enforces the paired host certificate pin while the WebView loads the host UI. */
public class PinnedWebViewClient extends BridgeWebViewClient {

    private static final String MISMATCH_HTML =
        "<!doctype html><html><head><meta charset=\"utf-8\">" +
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
        "<title>StoryForge</title></head><body><main><h1>StoryForge</h1>" +
        "<p>The host certificate does not match the saved fingerprint. " +
        "Pair this device again with a new QR code. If this was unexpected, " +
        "check the network connection.</p></main></body></html>";

    private final Bridge bridge;
    private final AtomicBoolean recovering = new AtomicBoolean(false);

    public PinnedWebViewClient(Bridge bridge) {
        super(bridge);
        this.bridge = bridge;
    }

    @Override
    public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
        Uri uri = request == null ? null : request.getUrl();
        if (uri == null) {
            return super.shouldInterceptRequest(view, request);
        }
        PinnedHostStore.Pin pin = PinnedHostStore.get(bridge.getContext());
        if (
            pin == null ||
            pin.fingerprint == null ||
            !"https".equals(pin.scheme) ||
            !PinnedHostStore.matchesOrigin(pin, uri)
        ) {
            return super.shouldInterceptRequest(view, request);
        }
        try {
            if (!PinnedTls.verifyPeer(uri.toString(), pin.fingerprint)) {
                handleCertificateFailure();
                return blockedResponse();
            }
        } catch (IOException ex) {
            // The host is unreachable; let the WebView report the network error.
        }
        return super.shouldInterceptRequest(view, request);
    }

    @Override
    public void onReceivedSslError(WebView view, SslErrorHandler handler, SslError error) {
        if (handler == null) {
            return;
        }
        if (error == null || error.getUrl() == null) {
            handler.cancel();
            return;
        }
        Uri uri = Uri.parse(error.getUrl());
        PinnedHostStore.Pin pin = PinnedHostStore.get(bridge.getContext());
        if (
            pin != null &&
            pin.fingerprint != null &&
            "https".equals(pin.scheme) &&
            PinnedHostStore.matchesOrigin(pin, uri)
        ) {
            SslCertificate sslCertificate = error.getCertificate();
            X509Certificate certificate = sslCertificate == null ? null : sslCertificate.getX509Certificate();
            if (certificate != null && PinnedTls.fingerprintMatches(certificate, pin.fingerprint)) {
                try {
                    certificate.checkValidity();
                    handler.proceed();
                    return;
                } catch (Exception ignored) {
                    // Fall through to the mismatch recovery path.
                }
            }
            handleCertificateFailure();
        }
        handler.cancel();
    }

    private void handleCertificateFailure() {
        if (!recovering.compareAndSet(false, true)) {
            return;
        }
        PinnedHostStore.clear(bridge.getContext());
        String localUrl = bridge.getLocalUrl();
        if (localUrl == null || localUrl.isEmpty() || bridge.getActivity() == null) {
            recovering.set(false);
            return;
        }
        final String startUrl = localUrl.endsWith("/") ? localUrl : localUrl + "/";
        bridge.getActivity().runOnUiThread(() -> {
            try {
                WebView webView = bridge.getWebView();
                if (webView != null) {
                    webView.loadUrl(startUrl);
                }
            } finally {
                recovering.set(false);
            }
        });
    }

    private WebResourceResponse blockedResponse() {
        Map<String, String> headers = new HashMap<>();
        headers.put("Cache-Control", "no-store");
        return new WebResourceResponse(
            "text/html",
            StandardCharsets.UTF_8.name(),
            502,
            "Certificate mismatch",
            headers,
            new ByteArrayInputStream(MISMATCH_HTML.getBytes(StandardCharsets.UTF_8))
        );
    }
}
