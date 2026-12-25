const rememberedUserKey = 'kvmcontrol.remembered-user';

interface BrowserPassword extends Credential {
    readonly password: string;
}

type PasswordWindow = Window & {
    PasswordCredential?: new (data: { id: string; password: string }) => BrowserPassword;
};

function passwordConstructor() {
    return (window as PasswordWindow).PasswordCredential;
}

export function readRememberedUser(): string {
    try {
        const userName = localStorage.getItem(rememberedUserKey) || '';
        return userName.trim() === userName && userName.length <= 128 ? userName : '';
    } catch { return ''; }
}

export function forgetRememberedUser(): void {
    try { localStorage.removeItem(rememberedUserKey); } catch { /* Remembering is optional when storage is unavailable. */ }
}

export function rememberUser(userName: string): boolean {
    try {
        localStorage.setItem(rememberedUserKey, userName);
        return true;
    } catch { return false; }
}

export async function readBrowserPassword(userName: string, signal: AbortSignal): Promise<string | null> {
    try {
        if (!window.isSecureContext || !passwordConstructor() || !navigator.credentials) return null;
        const options: CredentialRequestOptions & { password: boolean } = { password: true, mediation: 'silent', signal };
        const credential = await navigator.credentials.get(options);
        if (signal.aborted || credential?.type !== 'password' || credential.id !== userName || !('password' in credential)) return null;
        return typeof credential.password === 'string' && credential.password.length <= 128 ? credential.password : null;
    } catch { return null; }
}

export async function saveBrowserPassword(userName: string, password: string): Promise<'requested' | 'unavailable' | 'refused'> {
    try {
        const PasswordCredential = passwordConstructor();
        if (!window.isSecureContext || !PasswordCredential || !navigator.credentials) return 'unavailable';
        // Only the browser credential manager receives the password; web storage holds the username alone.
        await navigator.credentials.store(new PasswordCredential({ id: userName, password }));
        return 'requested';
    } catch { return 'refused'; }
}
