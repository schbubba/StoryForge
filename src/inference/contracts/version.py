"""Wire contract version.

The ``/v1`` namespace is the compatibility boundary. Bump this only for a
breaking change to the HTTP schema (a removed field, a renamed field, a narrower
type, a new required field); such a change also needs a new route namespace.
Additive response fields keep the version, so clients must tolerate unknown
fields. This value is also the OpenAPI ``info.version`` used to version the
generated C# client; ``/v1/health.version`` remains the service build version.
"""

CONTRACT_VERSION = "1.0.0"
