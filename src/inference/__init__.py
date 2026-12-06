"""Provider-independent inference infrastructure.

The public surface is intentionally narrow: providers implement
:class:`inference.providers.base.InferenceProvider`, and consumers use the REST
API or the service layer. Provider-specific details never leak into contracts.
"""

__version__ = "0.1.0"

__all__ = ["__version__"]
