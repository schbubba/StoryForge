package dev.storivara.capacitornative;

import android.content.Context;
import android.content.SharedPreferences;
import android.net.Uri;
import java.net.MalformedURLException;
import java.net.URL;
import java.util.Locale;

/** Stores the single paired host origin and its confirmed leaf fingerprint. */
public final class PinnedHostStore {

    public static final class Pin {
        public final String origin;
        public final String scheme;
        public final String host;
        public final int port;
        public final String fingerprint;

        Pin(String origin, String scheme, String host, int port, String fingerprint) {
            this.origin = origin;
            this.scheme = scheme;
            this.host = host;
            this.port = port;
            this.fingerprint = fingerprint;
        }
    }

    private static final String PREFS = "storyforge_native";
    private static final String ORIGIN_KEY = "pinned_origin";
    private static final String FINGERPRINT_KEY = "pinned_fingerprint";

    private PinnedHostStore() {}

    public static Pin get(Context context) {
        if (context == null) {
            return null;
        }
        SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        return parsePin(prefs.getString(ORIGIN_KEY, null), prefs.getString(FINGERPRINT_KEY, null));
    }

    public static Pin save(Context context, String rawOrigin, String rawFingerprint) {
        if (context == null) {
            throw new IllegalArgumentException("The app context is unavailable.");
        }
        URL url = parseOrigin(rawOrigin);
        String scheme = url.getProtocol().toLowerCase(Locale.US);
        String host = normalizeHost(url.getHost());
        int port = url.getPort() == -1 ? defaultPort(scheme) : url.getPort();
        String origin = formatOrigin(scheme, host, port);
        String fingerprint = normalizeFingerprint(rawFingerprint);

        if ("https".equals(scheme)) {
            if (fingerprint == null || fingerprint.length() != 64) {
                throw new IllegalArgumentException(
                    "Enter a 64-character SHA-256 certificate fingerprint for the HTTPS host."
                );
            }
        } else if (fingerprint != null) {
            throw new IllegalArgumentException("A certificate fingerprint is only valid for an HTTPS host.");
        }

        SharedPreferences.Editor editor = context
            .getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .edit()
            .putString(ORIGIN_KEY, origin);
        if (fingerprint != null) {
            editor.putString(FINGERPRINT_KEY, fingerprint);
        } else {
            editor.remove(FINGERPRINT_KEY);
        }
        editor.commit();
        return new Pin(origin, scheme, host, port, fingerprint);
    }

    public static void clear(Context context) {
        if (context == null) {
            return;
        }
        context
            .getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .edit()
            .remove(ORIGIN_KEY)
            .remove(FINGERPRINT_KEY)
            .commit();
    }

    public static boolean matchesOrigin(Pin pin, Uri uri) {
        if (pin == null || uri == null) {
            return false;
        }
        String scheme = uri.getScheme() == null ? "" : uri.getScheme().toLowerCase(Locale.US);
        String host = normalizeHost(uri.getHost());
        int port = uri.getPort() == -1 ? defaultPort(scheme) : uri.getPort();
        return pin.scheme.equals(scheme) && pin.host.equals(host) && pin.port == port;
    }

    public static String normalizeFingerprint(String raw) {
        if (raw == null) {
            return null;
        }
        String normalized = raw
            .replace(":", "")
            .replace(" ", "")
            .replace("\t", "")
            .replace("\r", "")
            .replace("\n", "")
            .toLowerCase(Locale.US);
        if (normalized.isEmpty()) {
            return null;
        }
        for (int i = 0; i < normalized.length(); i++) {
            char c = normalized.charAt(i);
            boolean hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!hex) {
                return null;
            }
        }
        return normalized;
    }

    /** True when a paired HTTPS origin is stored, even if its fingerprint is missing or corrupt. */
    public static boolean hasStoredHttpsOrigin(Context context) {
        if (context == null) {
            return false;
        }
        String rawOrigin = context
            .getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            .getString(ORIGIN_KEY, null);
        if (rawOrigin == null || rawOrigin.trim().isEmpty()) {
            return false;
        }
        try {
            URL url = parseOrigin(rawOrigin);
            return "https".equalsIgnoreCase(url.getProtocol());
        } catch (IllegalArgumentException ex) {
            // A corrupt stored origin must fail closed rather than use system trust.
            return true;
        }
    }

    private static Pin parsePin(String rawOrigin, String rawFingerprint) {
        if (rawOrigin == null || rawOrigin.trim().isEmpty()) {
            return null;
        }
        try {
            URL url = parseOrigin(rawOrigin);
            String scheme = url.getProtocol().toLowerCase(Locale.US);
            String host = normalizeHost(url.getHost());
            int port = url.getPort() == -1 ? defaultPort(scheme) : url.getPort();
            String fingerprint = normalizeFingerprint(rawFingerprint);
            if ("https".equals(scheme)) {
                if (fingerprint == null || fingerprint.length() != 64) {
                    return null;
                }
            } else {
                fingerprint = null;
            }
            return new Pin(formatOrigin(scheme, host, port), scheme, host, port, fingerprint);
        } catch (IllegalArgumentException ex) {
            return null;
        }
    }

    private static URL parseOrigin(String raw) {
        if (raw == null) {
            throw new IllegalArgumentException("The host origin is required.");
        }
        URL url;
        try {
            url = new URL(raw.trim());
        } catch (MalformedURLException ex) {
            throw new IllegalArgumentException("Enter a valid host origin.");
        }
        String scheme = url.getProtocol().toLowerCase(Locale.US);
        if (!"http".equals(scheme) && !"https".equals(scheme)) {
            throw new IllegalArgumentException("The host origin must use http or https.");
        }
        if (url.getUserInfo() != null || url.getQuery() != null || url.getRef() != null) {
            throw new IllegalArgumentException(
                "The host origin must not include credentials, a query, or a fragment."
            );
        }
        String path = url.getPath();
        if (path != null && !path.isEmpty() && !"/".equals(path)) {
            throw new IllegalArgumentException("The host origin must not include a path.");
        }
        if (url.getHost() == null || url.getHost().isEmpty()) {
            throw new IllegalArgumentException("Enter a valid host origin.");
        }
        return url;
    }

    private static String normalizeHost(String host) {
        if (host == null) {
            return "";
        }
        String normalized = host.toLowerCase(Locale.US);
        if (normalized.startsWith("[") && normalized.endsWith("]")) {
            normalized = normalized.substring(1, normalized.length() - 1);
        }
        return normalized;
    }

    private static int defaultPort(String scheme) {
        return "https".equals(scheme) ? 443 : 80;
    }

    private static String formatOrigin(String scheme, String host, int port) {
        String hostPart = host.indexOf(':') >= 0 ? "[" + host + "]" : host;
        boolean isDefault = ("https".equals(scheme) && port == 443) || ("http".equals(scheme) && port == 80);
        return scheme + "://" + hostPart + (isDefault ? "" : ":" + port);
    }
}
