package io.ionic.sslpinning;

import android.content.Context;
import com.getcapacitor.Bridge;
import dev.storivara.capacitornative.PinnedHostStore;
import dev.storivara.capacitornative.PinnedTls;
import javax.net.ssl.SSLSocketFactory;

/**
 * CapacitorHttp discovers this class name through reflection on Android.
 * The dynamic pin is read from the paired host store for every request.
 */
public class SSLPinning {

    public SSLPinning() {}

    public SSLSocketFactory getSSLSocketFactory(Bridge bridge) {
        if (bridge == null || bridge.getContext() == null) {
            return null;
        }
        Context context = bridge.getContext();
        if (!PinnedHostStore.hasStoredHttpsOrigin(context)) {
            return null;
        }
        PinnedHostStore.Pin pin = PinnedHostStore.get(context);
        if (pin == null || pin.fingerprint == null || pin.fingerprint.isEmpty()) {
            // Fail closed: an HTTPS host was paired but its pin is missing or corrupt.
            try {
                return PinnedTls.rejectingSocketFactory();
            } catch (Exception ex) {
                throw new IllegalStateException("Cannot create the rejecting socket factory.", ex);
            }
        }
        try {
            return PinnedTls.socketFactoryForPin(pin.fingerprint);
        } catch (Exception ex) {
            throw new IllegalStateException("Cannot create the pinned socket factory.", ex);
        }
    }
}
