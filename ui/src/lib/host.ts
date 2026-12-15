export const hostKey = 'storivara.host';
export const hostFingerprintKey = 'storivara.hostFingerprint';

export const savedHost = () => window.localStorage.getItem(hostKey);

export const savedHostFingerprint = () =>
  window.localStorage.getItem(hostFingerprintKey);

export function saveHostPairing(host: string, fingerprint: string | null) {
  window.localStorage.setItem(hostKey, host);
  if (fingerprint) {
    window.localStorage.setItem(hostFingerprintKey, fingerprint);
  } else {
    window.localStorage.removeItem(hostFingerprintKey);
  }
}

export function clearHostPairing() {
  window.localStorage.removeItem(hostKey);
  window.localStorage.removeItem(hostFingerprintKey);
}
