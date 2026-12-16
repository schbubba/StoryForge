"""Owner-only filesystem permissions shared by runtime state stores.

The runtime database and the secret vault hold sensitive local state. On POSIX
they use owner-only modes; on Windows they replace the inherited DACL with one
full-control ACE for the current user.
"""

from __future__ import annotations

import ctypes
import os
from ctypes import wintypes
from functools import lru_cache
from pathlib import Path
from typing import Any

# Windows security constants for an owner-only DACL. The DACL replaces inherited
# access, so the file stays readable only by this account.
_TOKEN_QUERY = 0x0008
_TOKEN_USER = 1
_SE_FILE_OBJECT = 1
_ACL_REVISION = 2
_FILE_ALL_ACCESS = 0x1F01FF
_DACL_SECURITY_INFORMATION = 0x00000004
_PROTECTED_DACL_SECURITY_INFORMATION = 0x80000000

_WINDOWS_API: tuple[Any, Any] | None = None


class _SidAndAttributes(ctypes.Structure):
    _fields_ = [("Sid", ctypes.c_void_p), ("Attributes", wintypes.DWORD)]


class _TokenUser(ctypes.Structure):
    _fields_ = [("User", _SidAndAttributes)]


def _windows_api() -> tuple[Any, Any]:
    """Return advapi32 and kernel32 with typed signatures for DACL calls."""
    global _WINDOWS_API
    if _WINDOWS_API is not None:
        return _WINDOWS_API

    advapi32 = ctypes.WinDLL("advapi32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    advapi32.OpenProcessToken.argtypes = [
        wintypes.HANDLE,
        wintypes.DWORD,
        ctypes.POINTER(wintypes.HANDLE),
    ]
    advapi32.OpenProcessToken.restype = wintypes.BOOL
    advapi32.GetTokenInformation.argtypes = [
        wintypes.HANDLE,
        ctypes.c_int,
        ctypes.c_void_p,
        wintypes.DWORD,
        ctypes.POINTER(wintypes.DWORD),
    ]
    advapi32.GetTokenInformation.restype = wintypes.BOOL
    advapi32.GetLengthSid.argtypes = [ctypes.c_void_p]
    advapi32.GetLengthSid.restype = wintypes.DWORD
    advapi32.InitializeAcl.argtypes = [
        ctypes.c_void_p,
        wintypes.DWORD,
        wintypes.DWORD,
    ]
    advapi32.InitializeAcl.restype = wintypes.BOOL
    advapi32.AddAccessAllowedAce.argtypes = [
        ctypes.c_void_p,
        wintypes.DWORD,
        wintypes.DWORD,
        ctypes.c_void_p,
    ]
    advapi32.AddAccessAllowedAce.restype = wintypes.BOOL
    advapi32.SetNamedSecurityInfoW.argtypes = [
        wintypes.LPWSTR,
        ctypes.c_int,
        wintypes.DWORD,
        ctypes.c_void_p,
        ctypes.c_void_p,
        ctypes.c_void_p,
        ctypes.c_void_p,
    ]
    advapi32.SetNamedSecurityInfoW.restype = wintypes.DWORD
    kernel32.GetCurrentProcess.restype = wintypes.HANDLE
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel32.CloseHandle.restype = wintypes.BOOL
    _WINDOWS_API = (advapi32, kernel32)
    return _WINDOWS_API


@lru_cache(maxsize=1)
def _windows_current_sid() -> bytes:
    """Return this process user's SID as bytes."""
    advapi32, kernel32 = _windows_api()
    token = wintypes.HANDLE()
    if not advapi32.OpenProcessToken(
        kernel32.GetCurrentProcess(), _TOKEN_QUERY, ctypes.byref(token)
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        size = wintypes.DWORD()
        advapi32.GetTokenInformation(token, _TOKEN_USER, None, 0, ctypes.byref(size))
        if not size.value:
            raise ctypes.WinError(ctypes.get_last_error())
        buffer = ctypes.create_string_buffer(size.value)
        if not advapi32.GetTokenInformation(
            token, _TOKEN_USER, buffer, size, ctypes.byref(size)
        ):
            raise ctypes.WinError(ctypes.get_last_error())
        user = ctypes.cast(buffer, ctypes.POINTER(_TokenUser)).contents
        length = advapi32.GetLengthSid(user.User.Sid)
        if not length:
            raise ctypes.WinError(ctypes.get_last_error())
        return ctypes.string_at(user.User.Sid, length)
    finally:
        kernel32.CloseHandle(token)


def set_windows_owner_only(path: Path) -> None:
    """Replace a file or directory DACL with one full-control ACE for this user."""
    advapi32, _ = _windows_api()
    sid = ctypes.create_string_buffer(_windows_current_sid())
    acl = ctypes.create_string_buffer(1024)
    if not advapi32.InitializeAcl(
        ctypes.cast(acl, ctypes.c_void_p), len(acl), _ACL_REVISION
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    if not advapi32.AddAccessAllowedAce(
        ctypes.cast(acl, ctypes.c_void_p),
        _ACL_REVISION,
        _FILE_ALL_ACCESS,
        ctypes.cast(sid, ctypes.c_void_p),
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    result = advapi32.SetNamedSecurityInfoW(
        str(path.resolve()),
        _SE_FILE_OBJECT,
        _DACL_SECURITY_INFORMATION | _PROTECTED_DACL_SECURITY_INFORMATION,
        None,
        None,
        ctypes.cast(acl, ctypes.c_void_p),
        None,
    )
    if result:
        raise ctypes.WinError(result)


def restrict_owner_only(path: Path, mode: int) -> None:
    """Restrict a file or directory to the current user."""
    if os.name == "nt":
        set_windows_owner_only(path)
    else:
        path.chmod(mode)


__all__ = ["restrict_owner_only", "set_windows_owner_only"]
