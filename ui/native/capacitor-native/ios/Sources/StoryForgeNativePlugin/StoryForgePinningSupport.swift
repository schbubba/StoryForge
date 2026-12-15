import Capacitor
import CryptoKit
import Foundation
import Security

struct PinnedHost {
    let origin: String
    let scheme: String
    let host: String
    let port: Int
    let fingerprint: String?
}

enum PinnedHostStore {
    private static let originKey = "storyforge.pinnedOrigin"
    private static let fingerprintKey = "storyforge.pinnedFingerprint"

    static func current() -> PinnedHost? {
        let defaults = UserDefaults.standard
        guard
            let storedOrigin = defaults.string(forKey: originKey),
            let origin = canonicalOrigin(storedOrigin),
            let parts = originParts(origin)
        else {
            return nil
        }
        let fingerprint = normalizeFingerprint(defaults.string(forKey: fingerprintKey))
        if parts.scheme == "https" {
            if let fingerprint, fingerprint.count == 64 {
                return PinnedHost(
                    origin: origin,
                    scheme: parts.scheme,
                    host: parts.host,
                    port: parts.port,
                    fingerprint: fingerprint
                )
            }
            // An HTTPS host with a corrupt or missing pin must fail closed.
            return PinnedHost(
                origin: origin,
                scheme: parts.scheme,
                host: parts.host,
                port: parts.port,
                fingerprint: nil
            )
        }
        return PinnedHost(
            origin: origin,
            scheme: parts.scheme,
            host: parts.host,
            port: parts.port,
            fingerprint: nil
        )
    }

    @discardableResult
    static func save(origin rawOrigin: String, fingerprint rawFingerprint: String?) throws -> PinnedHost {
        guard let origin = canonicalOrigin(rawOrigin), let parts = originParts(origin) else {
            throw NSError(
                domain: "StoryForgeNative",
                code: 1,
                userInfo: [NSLocalizedDescriptionKey: "Enter a valid host origin."]
            )
        }
        if parts.scheme == "https" {
            guard let fingerprint = normalizeFingerprint(rawFingerprint), fingerprint.count == 64 else {
                throw NSError(
                    domain: "StoryForgeNative",
                    code: 2,
                    userInfo: [
                        NSLocalizedDescriptionKey:
                            "Enter a 64-character SHA-256 certificate fingerprint for the HTTPS host."
                    ]
                )
            }
            UserDefaults.standard.set(origin, forKey: originKey)
            UserDefaults.standard.set(fingerprint, forKey: fingerprintKey)
            return PinnedHost(
                origin: origin,
                scheme: parts.scheme,
                host: parts.host,
                port: parts.port,
                fingerprint: fingerprint
            )
        }
        if let fingerprint = normalizeFingerprint(rawFingerprint), !fingerprint.isEmpty {
            throw NSError(
                domain: "StoryForgeNative",
                code: 3,
                userInfo: [NSLocalizedDescriptionKey: "A certificate fingerprint is only valid for an HTTPS host."]
            )
        }
        UserDefaults.standard.set(origin, forKey: originKey)
        UserDefaults.standard.removeObject(forKey: fingerprintKey)
        return PinnedHost(
            origin: origin,
            scheme: parts.scheme,
            host: parts.host,
            port: parts.port,
            fingerprint: nil
        )
    }

    static func clear() {
        UserDefaults.standard.removeObject(forKey: originKey)
        UserDefaults.standard.removeObject(forKey: fingerprintKey)
    }

    static func canonicalOrigin(_ raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard
            let components = URLComponents(string: trimmed),
            let scheme = components.scheme?.lowercased(),
            scheme == "http" || scheme == "https",
            let host = normalizeHost(components.host),
            components.user == nil,
            components.password == nil,
            components.query == nil,
            components.fragment == nil,
            components.path.isEmpty || components.path == "/"
        else {
            return nil
        }
        var port = components.port
        if (scheme == "https" && port == 443) || (scheme == "http" && port == 80) {
            port = nil
        }
        let hostPart = host.contains(":") ? "[\(host)]" : host
        if let port {
            return "\(scheme)://\(hostPart):\(port)"
        }
        return "\(scheme)://\(hostPart)"
    }

    static func normalizeFingerprint(_ raw: String?) -> String? {
        guard let raw else {
            return nil
        }
        let normalized = raw.filter { !$0.isWhitespace && $0 != ":" }.lowercased()
        guard !normalized.isEmpty, normalized.allSatisfy({ $0.isHexDigit }) else {
            return nil
        }
        return normalized
    }

    static func matches(origin: PinnedHost, url: URL) -> Bool {
        guard
            let components = URLComponents(url: url, resolvingAgainstBaseURL: false),
            let scheme = components.scheme?.lowercased(),
            scheme == origin.scheme,
            let host = normalizeHost(components.host),
            host == origin.host
        else {
            return false
        }
        let port = components.port ?? defaultPort(scheme)
        return port == origin.port
    }

    static func matches(origin: PinnedHost, protectionSpace: URLProtectionSpace) -> Bool {
        let scheme = (protectionSpace.protocol ?? "").lowercased()
        guard scheme == origin.scheme else {
            return false
        }
        guard let host = normalizeHost(protectionSpace.host), host == origin.host else {
            return false
        }
        let port = protectionSpace.port > 0 ? protectionSpace.port : defaultPort(scheme)
        return port == origin.port
    }

    private static func originParts(_ origin: String) -> (scheme: String, host: String, port: Int)? {
        guard
            let components = URLComponents(string: origin),
            let scheme = components.scheme?.lowercased(),
            let host = normalizeHost(components.host)
        else {
            return nil
        }
        return (scheme, host, components.port ?? defaultPort(scheme))
    }

    private static func normalizeHost(_ raw: String?) -> String? {
        guard let raw else {
            return nil
        }
        var host = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if host.hasPrefix("[") && host.hasSuffix("]") {
            host = String(host.dropFirst().dropLast())
        }
        return host.isEmpty ? nil : host
    }

    private static func defaultPort(_ scheme: String) -> Int {
        scheme == "https" ? 443 : 80
    }
}

struct StoryForgeTrustResult {
    let accepted: Bool
    let observedFingerprint: String?
    let fingerprintMatched: Bool?
}

enum StoryForgeTls {
    static func hash(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    static func fingerprint(of certificate: SecCertificate) -> String {
        hash(SecCertificateCopyData(certificate) as Data)
    }

    static func evaluate(
        trust: SecTrust,
        host: String,
        expectedFingerprint: String?
    ) -> StoryForgeTrustResult {
        guard
            let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate],
            let leaf = chain.first
        else {
            return StoryForgeTrustResult(accepted: false, observedFingerprint: nil, fingerprintMatched: nil)
        }
        let observed = fingerprint(of: leaf)
        guard let expectedFingerprint else {
            return StoryForgeTrustResult(
                accepted: true,
                observedFingerprint: observed,
                fingerprintMatched: nil
            )
        }
        guard observed == expectedFingerprint else {
            return StoryForgeTrustResult(
                accepted: false,
                observedFingerprint: observed,
                fingerprintMatched: false
            )
        }

        let policy = SecPolicyCreateSSL(true, host as CFString)
        SecTrustSetPolicies(trust, [policy] as CFArray)
        SecTrustSetAnchorCertificates(trust, [leaf] as CFArray)
        SecTrustSetAnchorCertificatesOnly(trust, true)
        SecTrustSetNetworkFetchAllowed(trust, false)
        var error: CFError?
        let valid = SecTrustEvaluateWithError(trust, &error)
        return StoryForgeTrustResult(
            accepted: valid,
            observedFingerprint: observed,
            fingerprintMatched: true
        )
    }
}

final class PinnedProbeDelegate: NSObject, URLSessionDelegate, URLSessionTaskDelegate {
    private let expectedFingerprint: String?
    private let lock = NSLock()
    private var _observedFingerprint: String?
    private var _pinMismatch = false
    private var _certificateError = false

    init(expectedFingerprint: String?) {
        self.expectedFingerprint = expectedFingerprint
    }

    var observedFingerprint: String? {
        lock.lock()
        defer { lock.unlock() }
        return _observedFingerprint
    }

    var pinMismatch: Bool {
        lock.lock()
        defer { lock.unlock() }
        return _pinMismatch
    }

    var certificateError: Bool {
        lock.lock()
        defer { lock.unlock() }
        return _certificateError
    }

    func urlSession(
        _ session: URLSession,
        didReceive challenge: URLAuthenticationChallenge,
        completionHandler: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void
    ) {
        guard
            challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
            let trust = challenge.protectionSpace.serverTrust
        else {
            completionHandler(.performDefaultHandling, nil)
            return
        }
        let expected = expectedFingerprint
        let result = StoryForgeTls.evaluate(
            trust: trust,
            host: challenge.protectionSpace.host,
            expectedFingerprint: expected
        )
        lock.lock()
        if let observed = result.observedFingerprint {
            _observedFingerprint = observed
        }
        if expected != nil {
            if result.observedFingerprint == nil || result.fingerprintMatched == false {
                _pinMismatch = true
            } else if !result.accepted {
                _certificateError = true
            }
        } else if result.observedFingerprint == nil || !result.accepted {
            _certificateError = true
        }
        lock.unlock()

        if result.accepted {
            completionHandler(.useCredential, URLCredential(trust: trust))
        } else {
            completionHandler(.cancelAuthenticationChallenge, nil)
        }
    }

    func urlSession(
        _ session: URLSession,
        task: URLSessionTask,
        willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest,
        completionHandler: @escaping (URLRequest?) -> Void
    ) {
        completionHandler(nil)
    }
}

final class PinnedHttpDelegate: NSObject, URLSessionDelegate, URLSessionTaskDelegate {
    private let pinned: PinnedHost
    private let disableRedirects: Bool
    private let lock = NSLock()
    private var _pinError = false

    init(pinned: PinnedHost, disableRedirects: Bool) {
        self.pinned = pinned
        self.disableRedirects = disableRedirects
    }

    var pinError: Bool {
        lock.lock()
        defer { lock.unlock() }
        return _pinError
    }

    func urlSession(
        _ session: URLSession,
        didReceive challenge: URLAuthenticationChallenge,
        completionHandler: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void
    ) {
        guard
            challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust
        else {
            completionHandler(.performDefaultHandling, nil)
            return
        }
        guard
            pinned.scheme == "https",
            let fingerprint = pinned.fingerprint,
            PinnedHostStore.matches(origin: pinned, protectionSpace: challenge.protectionSpace),
            let trust = challenge.protectionSpace.serverTrust
        else {
            lock.lock()
            _pinError = true
            lock.unlock()
            completionHandler(.cancelAuthenticationChallenge, nil)
            return
        }
        let result = StoryForgeTls.evaluate(
            trust: trust,
            host: pinned.host,
            expectedFingerprint: fingerprint
        )
        if !result.accepted {
            lock.lock()
            _pinError = true
            lock.unlock()
            completionHandler(.cancelAuthenticationChallenge, nil)
            return
        }
        completionHandler(.useCredential, URLCredential(trust: trust))
    }

    func urlSession(
        _ session: URLSession,
        task: URLSessionTask,
        willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest,
        completionHandler: @escaping (URLRequest?) -> Void
    ) {
        if disableRedirects {
            completionHandler(nil)
            return
        }
        if let url = request.url, PinnedHostStore.matches(origin: pinned, url: url) {
            completionHandler(request)
        } else {
            completionHandler(nil)
        }
    }
}

func isCertificateURLSessionError(_ error: NSError) -> Bool {
    guard error.domain == NSURLErrorDomain else {
        return false
    }
    return [
        NSURLErrorServerCertificateUntrusted,
        NSURLErrorServerCertificateHasBadDate,
        NSURLErrorServerCertificateHasUnknownRoot,
        NSURLErrorServerCertificateNotYetValid,
        NSURLErrorSecureConnectionFailed
    ].contains(error.code)
}
