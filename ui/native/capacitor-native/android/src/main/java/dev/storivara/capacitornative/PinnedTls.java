package dev.storivara.capacitornative;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.MalformedURLException;
import java.net.URL;
import java.net.URLConnection;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.security.cert.Certificate;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLException;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

/** Leaf SHA-256 certificate pinning helpers shared by the plugin and WebView. */
public final class PinnedTls {

    public static final class ProbeReply {
        public final int status;
        public final String body;
        public final String fingerprint;

        ProbeReply(int status, String body, String fingerprint) {
            this.status = status;
            this.body = body;
            this.fingerprint = fingerprint;
        }
    }

    public static final class PinMismatchException extends Exception {
        public PinMismatchException(String message) {
            super(message);
        }
    }

    public static final class CertificateFailureException extends Exception {
        public CertificateFailureException(String message) {
            super(message);
        }
    }

    private static final int TIMEOUT_MS = 5000;
    private static final int MAX_BODY_BYTES = 1024 * 1024;
    private static final Map<String, SSLSocketFactory> CACHE = new HashMap<>();
    private static volatile SSLSocketFactory rejectingFactory;

    private PinnedTls() {}

    public static ProbeReply probe(String rawUrl, String rawExpectedPin)
        throws IOException, PinMismatchException, CertificateFailureException {
        String expectedPin = PinnedHostStore.normalizeFingerprint(rawExpectedPin);
        if (rawExpectedPin != null && !rawExpectedPin.trim().isEmpty()) {
            if (expectedPin == null || expectedPin.length() != 64) {
                throw new CertificateFailureException("The certificate fingerprint is not valid.");
            }
        }

        URL url;
        try {
            url = new URL(rawUrl);
        } catch (MalformedURLException ex) {
            throw new IOException("The host URL is not valid.", ex);
        }
        URLConnection connection = url.openConnection();
        connection.setConnectTimeout(TIMEOUT_MS);
        connection.setReadTimeout(TIMEOUT_MS);
        connection.setRequestProperty("Accept", "application/json");
        if (connection instanceof HttpURLConnection) {
            ((HttpURLConnection) connection).setInstanceFollowRedirects(false);
        }

        HttpsURLConnection https = connection instanceof HttpsURLConnection
            ? (HttpsURLConnection) connection
            : null;
        if (https != null) {
            try {
                // With no confirmed pin yet, read the presented leaf for the confirmation screen.
                // The pin is not stored until the user confirms it.
                https.setSSLSocketFactory(
                    expectedPin == null ? trustAllSocketFactory() : socketFactoryForPin(expectedPin)
                );
            } catch (Exception ex) {
                throw new CertificateFailureException("Cannot prepare the certificate check.");
            }
        }

        HttpURLConnection http = (HttpURLConnection) connection;
        http.setRequestMethod("GET");
        try {
            int status = http.getResponseCode();
            String fingerprint = null;
            if (https != null) {
                Certificate[] certificates = https.getServerCertificates();
                if (certificates != null && certificates.length > 0 && certificates[0] instanceof X509Certificate) {
                    fingerprint = fingerprint((X509Certificate) certificates[0]);
                }
            }
            if (expectedPin != null && !expectedPin.equals(fingerprint)) {
                throw new PinMismatchException("The host certificate does not match the confirmed fingerprint.");
            }
            InputStream stream = status >= 400 ? http.getErrorStream() : http.getInputStream();
            String body = stream == null ? "" : readBody(stream);
            return new ProbeReply(status, body, fingerprint);
        } catch (SSLException ex) {
            if (expectedPin != null && isPinMismatch(ex)) {
                throw new PinMismatchException(
                    "The host certificate does not match the confirmed fingerprint."
                );
            }
            throw new CertificateFailureException("The host certificate could not be verified.");
        } finally {
            http.disconnect();
        }
    }

    public static boolean verifyPeer(String rawUrl, String rawPin) throws IOException {
        String pin = PinnedHostStore.normalizeFingerprint(rawPin);
        if (pin == null || pin.length() != 64) {
            return false;
        }
        URL url;
        try {
            url = new URL(rawUrl);
        } catch (MalformedURLException ex) {
            return false;
        }
        if (!"https".equalsIgnoreCase(url.getProtocol())) {
            return true;
        }
        int port = url.getPort() == -1 ? 443 : url.getPort();
        SSLSocket socket = null;
        try {
            SSLSocketFactory factory = socketFactoryForPin(pin);
            socket = (SSLSocket) factory.createSocket();
            socket.connect(new InetSocketAddress(url.getHost(), port), TIMEOUT_MS);
            socket.setSoTimeout(TIMEOUT_MS);
            socket.startHandshake();
            return true;
        } catch (Exception ex) {
            if (ex instanceof IOException && !(ex instanceof SSLException)) {
                throw (IOException) ex;
            }
            return false;
        } finally {
            if (socket != null) {
                try {
                    socket.close();
                } catch (IOException ignored) {
                    // The handshake result is already decided.
                }
            }
        }
    }

    public static String fingerprint(X509Certificate certificate) {
        try {
            return sha256Hex(certificate.getEncoded());
        } catch (Exception ex) {
            return "";
        }
    }

    public static String sha256Hex(byte[] data) {
        try {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            byte[] hash = digest.digest(data);
            StringBuilder builder = new StringBuilder(hash.length * 2);
            for (byte value : hash) {
                builder.append(String.format(Locale.US, "%02x", value & 0xff));
            }
            return builder.toString();
        } catch (Exception ex) {
            throw new IllegalStateException("SHA-256 is not available.", ex);
        }
    }

    public static boolean fingerprintMatches(X509Certificate certificate, String expectedPin) {
        if (certificate == null) {
            return false;
        }
        String expected = PinnedHostStore.normalizeFingerprint(expectedPin);
        if (expected == null) {
            return false;
        }
        return expected.equals(fingerprint(certificate));
    }

    public static SSLSocketFactory socketFactoryForPin(String rawPin) throws Exception {
        final String pin = PinnedHostStore.normalizeFingerprint(rawPin);
        if (pin == null || pin.length() != 64) {
            throw new IllegalArgumentException("Invalid certificate fingerprint.");
        }
        synchronized (CACHE) {
            SSLSocketFactory existing = CACHE.get(pin);
            if (existing != null) {
                return existing;
            }
            SSLContext context = SSLContext.getInstance("TLS");
            context.init(null, new TrustManager[] { new PinnedTrustManager(pin) }, new SecureRandom());
            SSLSocketFactory factory = context.getSocketFactory();
            CACHE.put(pin, factory);
            return factory;
        }
    }

    /** Rejects every connection; used when a paired HTTPS origin has no valid pin. */
    public static SSLSocketFactory rejectingSocketFactory() throws Exception {
        SSLSocketFactory existing = rejectingFactory;
        if (existing != null) {
            return existing;
        }
        synchronized (PinnedTls.class) {
            if (rejectingFactory != null) {
                return rejectingFactory;
            }
            SSLContext context = SSLContext.getInstance("TLS");
            context.init(
                null,
                new TrustManager[] {
                    new X509TrustManager() {
                        @Override
                        public void checkClientTrusted(X509Certificate[] chain, String authType)
                            throws CertificateException {
                            throw new CertificateException("Certificate pin missing or invalid.");
                        }

                        @Override
                        public void checkServerTrusted(X509Certificate[] chain, String authType)
                            throws CertificateException {
                            throw new CertificateException("Certificate pin missing or invalid.");
                        }

                        @Override
                        public X509Certificate[] getAcceptedIssuers() {
                            return new X509Certificate[0];
                        }
                    }
                },
                new SecureRandom()
            );
            rejectingFactory = context.getSocketFactory();
            return rejectingFactory;
        }
    }

    private static SSLSocketFactory trustAllSocketFactory() throws Exception {
        SSLContext context = SSLContext.getInstance("TLS");
        context.init(
            null,
            new TrustManager[] {
                new X509TrustManager() {
                    @Override
                    public void checkClientTrusted(X509Certificate[] chain, String authType) {}

                    @Override
                    public void checkServerTrusted(X509Certificate[] chain, String authType) {}

                    @Override
                    public X509Certificate[] getAcceptedIssuers() {
                        return new X509Certificate[0];
                    }
                }
            },
            new SecureRandom()
        );
        return context.getSocketFactory();
    }

    private static String readBody(InputStream stream) throws IOException {
        try (InputStream input = stream; ByteArrayOutputStream output = new ByteArrayOutputStream()) {
            byte[] buffer = new byte[8192];
            int total = 0;
            int read;
            while (total < MAX_BODY_BYTES && (read = input.read(buffer)) != -1) {
                int allowed = Math.min(read, MAX_BODY_BYTES - total);
                output.write(buffer, 0, allowed);
                total += allowed;
            }
            return new String(output.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    private static boolean isPinMismatch(Throwable error) {
        Throwable current = error;
        while (current != null) {
            String message = current.getMessage();
            if (message != null && message.toLowerCase(Locale.US).contains("pin mismatch")) {
                return true;
            }
            current = current.getCause();
        }
        return false;
    }

    private static final class PinnedTrustManager implements X509TrustManager {
        private final String expectedPin;

        PinnedTrustManager(String expectedPin) {
            this.expectedPin = expectedPin;
        }

        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType) throws CertificateException {
            throw new CertificateException("Client certificates are not trusted.");
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType) throws CertificateException {
            if (chain == null || chain.length == 0) {
                throw new CertificateException("The host did not present a certificate.");
            }
            X509Certificate leaf = chain[0];
            leaf.checkValidity();
            if (!expectedPin.equals(fingerprint(leaf))) {
                throw new CertificateException("Certificate pin mismatch.");
            }
        }

        @Override
        public X509Certificate[] getAcceptedIssuers() {
            return new X509Certificate[0];
        }
    }
}
