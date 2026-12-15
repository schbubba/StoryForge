package dev.storivara.capacitornative;

import android.net.Uri;
import com.getcapacitor.Bridge;
import com.getcapacitor.JSObject;
import com.getcapacitor.Plugin;
import com.getcapacitor.PluginCall;
import com.getcapacitor.PluginMethod;
import com.getcapacitor.annotation.CapacitorPlugin;
import java.net.URL;
import java.util.Locale;

@CapacitorPlugin(name = "StoryForgeNative")
public class StoryForgeNativePlugin extends Plugin {

    @Override
    public void load() {
        super.load();
        try {
            Bridge bridge = getBridge();
            if (bridge != null && !(bridge.getWebViewClient() instanceof PinnedWebViewClient)) {
                bridge.setWebViewClient(new PinnedWebViewClient(bridge));
            }
            // Reference the CapacitorHttp reflection hook so release builds keep it.
            Class.forName("io.ionic.sslpinning.SSLPinning");
        } catch (Exception ignored) {
            // The bridge still works; the probe reports a missing pin if the helper failed to load.
        }
    }

    @PluginMethod
    public void probe(PluginCall call) {
        String url = call.getString("url");
        if (url == null || url.trim().isEmpty()) {
            call.reject("Enter a full host URL.", "INVALID_URL");
            return;
        }
        String fingerprint = call.getString("fingerprint");
        try {
            PinnedTls.ProbeReply reply = PinnedTls.probe(url.trim(), fingerprint);
            JSObject result = new JSObject();
            result.put("status", reply.status);
            result.put("body", reply.body);
            if (reply.fingerprint != null) {
                result.put("fingerprint", reply.fingerprint);
            }
            call.resolve(result);
        } catch (PinnedTls.PinMismatchException ex) {
            call.reject(ex.getMessage(), "CERTIFICATE_PIN_MISMATCH");
        } catch (PinnedTls.CertificateFailureException ex) {
            call.reject(ex.getMessage(), "CERTIFICATE_ERROR");
        } catch (Exception ex) {
            String message = ex.getMessage();
            call.reject(message == null || message.isEmpty() ? "Cannot reach the host." : message, "CONNECT_FAILED");
        }
    }

    @PluginMethod
    public void setPinnedHost(PluginCall call) {
        String origin = call.getString("origin");
        String fingerprint = call.getString("fingerprint");
        try {
            PinnedHostStore.save(getContext(), origin, fingerprint);
            call.resolve();
        } catch (IllegalArgumentException ex) {
            call.reject(ex.getMessage(), "INVALID_PIN");
        } catch (Exception ex) {
            call.reject("Cannot save the certificate pin.", "PIN_STORE_FAILED");
        }
    }

    @PluginMethod
    public void clearPinnedHost(PluginCall call) {
        PinnedHostStore.clear(getContext());
        call.resolve();
    }

    @Override
    public Boolean shouldOverrideLoad(Uri url) {
        if (url == null || url.getScheme() == null) {
            return null;
        }
        String scheme = url.getScheme().toLowerCase(Locale.US);
        if (!"http".equals(scheme) && !"https".equals(scheme)) {
            return null;
        }
        Bridge bridge = getBridge();
        if (bridge != null && isLocalOrigin(bridge, url, scheme)) {
            return false;
        }
        PinnedHostStore.Pin pin = PinnedHostStore.get(getContext());
        if (pin != null && PinnedHostStore.matchesOrigin(pin, url)) {
            return false;
        }
        // allowNavigation is a wildcard so the host UI receives the Capacitor bridge.
        // This check is the actual navigation allowlist.
        return true;
    }

    private boolean isLocalOrigin(Bridge bridge, Uri url, String scheme) {
        try {
            URL local = new URL(bridge.getLocalUrl());
            String localScheme = local.getProtocol().toLowerCase(Locale.US);
            String host = url.getHost() == null ? "" : url.getHost().toLowerCase(Locale.US);
            String localHost = local.getHost() == null ? "" : local.getHost().toLowerCase(Locale.US);
            int port = url.getPort() == -1 ? defaultPort(scheme) : url.getPort();
            int localPort = local.getPort() == -1 ? defaultPort(localScheme) : local.getPort();
            return localScheme.equals(scheme) && localHost.equals(host) && localPort == port;
        } catch (Exception ex) {
            return false;
        }
    }

    private static int defaultPort(String scheme) {
        return "https".equals(scheme) ? 443 : 80;
    }
}
