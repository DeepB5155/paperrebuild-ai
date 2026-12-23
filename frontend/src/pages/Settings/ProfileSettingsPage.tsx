import { useState, type FormEvent } from 'react';
import { Download, Save, Trash2, User as UserIcon } from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../../app/providers/AuthProvider';
import { ApiClientError } from '../../services/apiClient';
import { deleteAccount, exportPersonalData } from '../../services/commercialApi';

export function ProfileSettingsPage() {
  const { user, updateProfile, logout } = useAuth();
  const navigate = useNavigate();
  const [displayName, setDisplayName] = useState(user?.displayName ?? '');
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const [confirmEmail, setConfirmEmail] = useState('');
  const [deletePassword, setDeletePassword] = useState('');
  const [complianceStatus, setComplianceStatus] = useState<string | null>(null);
  const [deleting, setDeleting] = useState(false);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setMessage(null);
    setError(null);
    setSaving(true);
    try {
      await updateProfile({ displayName: displayName.trim() || null });
      setMessage('Profile updated.');
    } catch (err) {
      setError(err instanceof ApiClientError ? err.message : 'Failed to update profile.');
    } finally {
      setSaving(false);
    }
  }

  async function handleExportData() {
    setError(null);
    setComplianceStatus(null);
    try {
      const bundle = await exportPersonalData();
      const blob = new Blob([JSON.stringify(bundle, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = 'paperrebuild-personal-data-export.json';
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
      setComplianceStatus(
        `Exported ${bundle.projects.length} project(s) and ${bundle.invoices.length} invoice(s). Secret keys stripped: ${bundle.removedOriginalSecretsCount}.`,
      );
    } catch (err) {
      setError(err instanceof ApiClientError ? err.message : 'Unable to export personal data.');
    }
  }

  async function handleDeleteAccount(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setDeleting(true);
    try {
      await deleteAccount(confirmEmail.trim(), deletePassword);
      await logout();
      navigate('/login', { replace: true });
    } catch (err) {
      setError(err instanceof ApiClientError ? err.message : 'Unable to delete account.');
    } finally {
      setDeleting(false);
    }
  }

  return (
    <div className="max-w-2xl mx-auto space-y-6">
      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-6 space-y-5">
        <div className="flex items-center gap-3">
          <UserIcon className="h-5 w-5 text-indigo-400" />
          <div>
            <h1 className="text-xl font-semibold text-slate-100">Account &amp; Profile</h1>
            <p className="text-xs text-slate-400">Authenticated via JWT access &amp; rotating refresh tokens</p>
          </div>
        </div>

        {message && (
          <div className="rounded-lg border border-emerald-500/30 bg-emerald-950/30 px-3 py-2 text-sm text-emerald-200">
            {message}
          </div>
        )}
        {complianceStatus && (
          <div className="rounded-lg border border-sky-500/30 bg-sky-950/30 px-3 py-2 text-sm text-sky-200">
            {complianceStatus}
          </div>
        )}
        {error && (
          <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-sm text-rose-200">
            {error}
          </div>
        )}

        <form onSubmit={(e) => void handleSubmit(e)} className="space-y-4">
          <div>
            <label className="block text-xs font-medium text-slate-400 mb-1">Email</label>
            <input
              type="text"
              disabled
              value={user?.email ?? ''}
              className="w-full rounded-lg border border-slate-800 bg-slate-950/70 px-3 py-2 text-sm text-slate-400"
            />
          </div>

          <div>
            <label htmlFor="profile-display-name" className="block text-xs font-medium text-slate-300 mb-1">
              Display Name
            </label>
            <input
              id="profile-display-name"
              type="text"
              maxLength={160}
              value={displayName}
              onChange={(e) => setDisplayName(e.target.value)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
            />
          </div>

          <button
            type="submit"
            disabled={saving}
            className="inline-flex items-center gap-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-60 px-4 py-2 text-sm font-medium text-white transition cursor-pointer"
          >
            <Save className="h-4 w-4" />
            {saving ? 'Saving...' : 'Save Profile'}
          </button>
        </form>
      </div>

      {/* Phase 20 Compliance: Data Portability & Account Erasure */}
      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-6 space-y-5">
        <div className="space-y-1">
          <h2 className="text-base font-semibold text-slate-100">Data Portability &amp; Compliance Deletion</h2>
          <p className="text-xs text-slate-400">
            Export all owned project, billing, and audit data or permanently delete your account and stored images.
          </p>
        </div>

        <button
          type="button"
          onClick={() => void handleExportData()}
          className="inline-flex items-center gap-2 rounded-lg border border-sky-500/40 bg-sky-500/15 hover:bg-sky-500/25 px-4 py-2 text-xs font-medium text-sky-200 cursor-pointer"
        >
          <Download className="h-4 w-4" />
          Export Personal Data (JSON)
        </button>

        <form onSubmit={(e) => void handleDeleteAccount(e)} className="pt-4 border-t border-slate-800 space-y-3">
          <div className="text-xs font-medium text-rose-300">Danger Zone — Permanent Account Deletion</div>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <input
              type="email"
              required
              placeholder="Confirm your account email"
              value={confirmEmail}
              onChange={(e) => setConfirmEmail(e.target.value)}
              className="rounded-lg border border-rose-500/30 bg-slate-950 px-3 py-2 text-xs text-slate-100"
            />
            <input
              type="password"
              required
              placeholder="Enter password to confirm"
              value={deletePassword}
              onChange={(e) => setDeletePassword(e.target.value)}
              className="rounded-lg border border-rose-500/30 bg-slate-950 px-3 py-2 text-xs text-slate-100"
            />
          </div>
          <button
            type="submit"
            disabled={deleting}
            className="inline-flex items-center gap-1.5 rounded-lg bg-rose-600 hover:bg-rose-500 disabled:opacity-60 px-4 py-2 text-xs font-medium text-white cursor-pointer"
          >
            <Trash2 className="h-3.5 w-3.5" />
            {deleting ? 'Deleting Account...' : 'Delete My Account & Storage Data'}
          </button>
        </form>
      </div>
    </div>
  );
}
