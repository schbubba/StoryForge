import Capacitor
import Foundation
import WebKit

@objc(StoryForgeNativePlugin)
public class StoryForgeNativePlugin: CAPPlugin, CAPBridgedPlugin {
    public let identifier = "StoryForgeNativePlugin"
    public let jsName = "StoryForgeNative"
    public let pluginMethods: [CAPPluginMethod] = [
        CAPPluginMethod(name: "probe", returnType: CAPPluginReturnPromise),
        CAPPluginMethod(name: "setPinnedHost", returnType: CAPPluginReturnPromise),
        CAPPluginMethod(name: "clearPinnedHost", returnType: CAPPluginReturnPromise)
    ]

    override public func load() {
        // Keep the CapacitorHttp reflection hook linked into the app binary.
        _ = SSLPinningHttpRequestHandlerClass.self
    }

    override public func shouldOverrideLoad(_ navigationAction: WKNavigationAction) -> NSNumber? {
        guard
            let url = navigationAction.request.url,
            let scheme = url.scheme?.lowercased(),
            scheme == "http" || scheme == "https"
        else {
            return nil
        }
        guard let pinned = PinnedHostStore.current(), PinnedHostStore.matches(origin: pinned, url: url) else {
            // allowNavigation is a wildcard so the host UI receives the Capacitor bridge.
            // This check is the actual navigation allowlist.
            return NSNumber(value: true)
        }
        return NSNumber(value: false)
    }

    @objc override public func handleWKWebViewURLAuthenticationChallenge(
        _ challenge: URLAuthenticationChallenge,
        completionHandler: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void
    ) -> Bool {
        guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust else {
            return false
        }
        guard let pinned = PinnedHostStore.current(), pinned.scheme == "https" else {
            return false
        }
        guard let fingerprint = pinned.fingerprint else {
            completionHandler(.cancelAuthenticationChallenge, nil)
            showCertificateRecovery()
            return true
        }
        guard PinnedHostStore.matches(origin: pinned, protectionSpace: challenge.protectionSpace) else {
            completionHandler(.cancelAuthenticationChallenge, nil)
            return true
        }
        guard let trust = challenge.protectionSpace.serverTrust else {
            completionHandler(.cancelAuthenticationChallenge, nil)
            showCertificateRecovery()
            return true
        }
        let result = StoryForgeTls.evaluate(
            trust: trust,
            host: pinned.host,
            expectedFingerprint: fingerprint
        )
        if result.accepted {
            completionHandler(.useCredential, URLCredential(trust: trust))
        } else {
            completionHandler(.cancelAuthenticationChallenge, nil)
            showCertificateRecovery()
        }
        return true
    }

    @objc func probe(_ call: CAPPluginCall) {
        guard
            let rawUrl = call.getString("url")?.trimmingCharacters(in: .whitespacesAndNewlines),
            !rawUrl.isEmpty,
            let url = URL(string: rawUrl),
            let scheme = url.scheme?.lowercased(),
            scheme == "http" || scheme == "https",
            url.user == nil,
            url.password == nil
        else {
            call.reject("Enter a full host URL.", "INVALID_URL")
            return
        }

        var expectedFingerprint: String?
        if let rawFingerprint = call.getString("fingerprint"), !rawFingerprint.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            guard let normalized = PinnedHostStore.normalizeFingerprint(rawFingerprint), normalized.count == 64 else {
                call.reject("The pairing link has no valid certificate fingerprint.", "INVALID_FINGERPRINT")
                return
            }
            expectedFingerprint = normalized
        }

        var request = URLRequest(url: url)
        request.httpMethod = "GET"
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.timeoutInterval = 5

        let delegate = PinnedProbeDelegate(expectedFingerprint: expectedFingerprint)
        let session = URLSession(configuration: .ephemeral, delegate: delegate, delegateQueue: nil)
        let task = session.dataTask(with: request) { data, response, error in
            defer { session.finishTasksAndInvalidate() }
            if delegate.pinMismatch {
                call.reject(
                    "The host certificate does not match the confirmed fingerprint.",
                    "CERTIFICATE_PIN_MISMATCH"
                )
                return
            }
            if delegate.certificateError {
                call.reject("The host certificate could not be verified.", "CERTIFICATE_ERROR")
                return
            }
            if let error {
                let nsError = error as NSError
                if isCertificateURLSessionError(nsError) {
                    let code = expectedFingerprint == nil ? "CERTIFICATE_ERROR" : "CERTIFICATE_PIN_MISMATCH"
                    call.reject("The host certificate could not be verified.", code)
                    return
                }
                call.reject(error.localizedDescription, "CONNECT_FAILED")
                return
            }
            guard let http = response as? HTTPURLResponse else {
                call.reject("The host did not return an HTTP response.", "CONNECT_FAILED")
                return
            }
            let body = data.flatMap { String(data: $0, encoding: .utf8) } ?? ""
            var payload: [String: Any] = [
                "status": http.statusCode,
                "body": body
            ]
            if let observed = delegate.observedFingerprint {
                payload["fingerprint"] = observed
            }
            call.resolve(payload)
        }
        task.resume()
    }

    @objc func setPinnedHost(_ call: CAPPluginCall) {
        let origin = call.getString("origin") ?? ""
        let fingerprint = call.getString("fingerprint")
        do {
            _ = try PinnedHostStore.save(origin: origin, fingerprint: fingerprint)
            call.resolve()
        } catch {
            call.reject(error.localizedDescription, "INVALID_PIN")
        }
    }

    @objc func clearPinnedHost(_ call: CAPPluginCall) {
        PinnedHostStore.clear()
        call.resolve()
    }

    private func showCertificateRecovery() {
        PinnedHostStore.clear()
        DispatchQueue.main.async { [weak self] in
            guard let bridge = self?.bridge else {
                return
            }
            bridge.webView?.load(URLRequest(url: bridge.config.appStartServerURL))
        }
    }
}
