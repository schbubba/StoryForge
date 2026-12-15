import Capacitor
import Foundation

/**
 * CapacitorHttp discovers this class name through NSClassFromString on iOS.
 * Every patched fetch/XHR request is routed through the pinned URLSession delegate.
 */
@objc(SSLPinningHttpRequestHandlerClass)
public final class SSLPinningHttpRequestHandlerClass: NSObject {
    @objc public static func request(_ payload: NSDictionary) {
        guard let call = payload["call"] as? CAPPluginCall else {
            return
        }
        let httpMethod = payload["httpMethod"] as? String
        let config = payload["config"] as? InstanceConfiguration

        guard let pinned = PinnedHostStore.current(), pinned.scheme == "https" else {
            do {
                try HttpRequestHandler.request(call, httpMethod, config)
            } catch {
                let nsError = error as NSError
                call.reject(error.localizedDescription, nsError.domain, error)
            }
            return
        }
        guard let fingerprint = pinned.fingerprint else {
            call.reject(
                "The saved host certificate fingerprint is not valid. Pair this device again with a new QR code.",
                "CERTIFICATE_PIN_MISMATCH"
            )
            return
        }

        do {
            guard let rawUrlString = call.getString("url") else {
                throw URLError(.badURL)
            }
            var urlString = rawUrlString
            if urlString == urlString.removingPercentEncoding {
                guard let encoded = urlString.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) else {
                    throw URLError(.badURL)
                }
                urlString = encoded
            }
            guard let rawURL = URL(string: urlString) else {
                throw URLError(.badURL)
            }
            guard
                rawURL.scheme?.lowercased() == "https",
                PinnedHostStore.matches(origin: pinned, url: rawURL)
            else {
                call.reject(
                    "The host certificate pin does not match this request.",
                    "CERTIFICATE_PIN_MISMATCH"
                )
                return
            }

            var requestHeaders = (call.getObject("headers") ?? [:]) as [String: Any]
            if
                let userAgent = config?.overridenUserAgentString,
                requestHeaders["User-Agent"] == nil,
                requestHeaders["user-agent"] == nil
            {
                requestHeaders["User-Agent"] = userAgent
            }
            let params = (call.getObject("params") ?? [:]) as [String: Any]
            let method = httpMethod ?? call.getString("method", "GET")
            let responseType = call.getString("responseType") ?? "text"
            let dataType = call.getString("dataType") ?? "any"
            let shouldEncodeUrlParams = call.getBool("shouldEncodeUrlParams", true)
            let timeoutMs = call.getDouble("connectTimeout") ?? call.getDouble("readTimeout") ?? 600000.0
            let disableRedirects = call.getBool("disableRedirects") ?? false

            let builder = try HttpRequestHandler.CapacitorHttpRequestBuilder()
                .setUrl(urlString)
                .setMethod(method)
                .setUrlParams(params, shouldEncodeUrlParams)
                .openConnection()
                .build()
            builder.setRequestHeaders(requestHeaders)
            builder.setTimeout(timeoutMs / 1000.0)
            if let data = call.options["data"] as? JSValue {
                try builder.setRequestBody(data, dataType)
            }

            let delegate = PinnedHttpDelegate(pinned: pinned, disableRedirects: disableRedirects)
            let session = URLSession(configuration: .default, delegate: delegate, delegateQueue: nil)
            let task = session.dataTask(with: builder.getUrlRequest()) { data, response, error in
                session.finishTasksAndInvalidate()
                if delegate.pinError {
                    call.reject(
                        "The host certificate does not match the confirmed fingerprint.",
                        "CERTIFICATE_PIN_MISMATCH"
                    )
                    return
                }
                if let error {
                    let nsError = error as NSError
                    if isCertificateURLSessionError(nsError) {
                        call.reject(
                            "The host certificate does not match the confirmed fingerprint.",
                            "CERTIFICATE_PIN_MISMATCH",
                            error
                        )
                        return
                    }
                    call.reject(error.localizedDescription, nsError.domain, error)
                    return
                }
                guard let http = response as? HTTPURLResponse else {
                    call.reject("Missing HTTP response.")
                    return
                }
                HttpRequestHandler.setCookiesFromResponse(http, config)
                let type = ResponseType(rawValue: responseType) ?? .default
                call.resolve(HttpRequestHandler.buildResponse(data, http, responseType: type))
            }
            task.resume()
        } catch {
            let nsError = error as NSError
            call.reject(error.localizedDescription, nsError.domain, error)
        }
    }
}
