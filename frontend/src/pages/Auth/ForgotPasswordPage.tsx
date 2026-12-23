import { useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { KeyRound } from 'lucide-react';
import { forgotPassword, resetPassword } from '../../services/authApi';
import { ApiClientError } from '../../services/apiClient';

export function ForgotPasswordPage() {
  const [email, setEmail] = useState('');
  const [token, setToken] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  async function handleRequestReset(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setNotice(null);
    setSubmitting(true);
    try {
      const resp = await forgotPassword({ email });
      setNotice(`${resp.message} (In local dev, check backend Docker logs for the reset token.)`);
    } catch (err) {
      setError(err instanceof ApiClientError ? err.message : 'Unable to process reset request.');
    } finally {
      setSubmitting(false);
    }
  }

  async function handleCompleteReset(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setNotice(null);
    setSubmitting(true);
    try {
      const resp = await resetPassword({ token, newPassword });
      setNotice(resp.message);
      setToken('');
      setNewPassword('');
    } catch (err) {
      if (err instanceof ApiClientError) {
        const firstFieldError = err.errors ? Object.values(err.errors).flat()[0] : null;
        setError(firstFieldError || err.message);
      } else {
        setError('Unable to reset password.');
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="min-h-screen flex items-center justify-center bg-slate-950 px-4 py-8">
      <div className="w-full max-w-md rounded-2xl border border-slate-800 bg-slate-900/70 p-8 shadow-xl space-y-6">
        <div className="flex items-center gap-3">
          <div className="h-10 w-10 rounded-xl bg-indigo-500/20 border border-indigo-400/30 flex items-center justify-center text-indigo-300">
            <KeyRound className="h-5 w-5" />
          </div>
          <div>
            <h1 className="text-xl font-semibold text-slate-100">Password Reset</h1>
            <p className="text-xs text-slate-400">Single-use expiring reset token</p>
          </div>
        </div>

        {notice && (
          <div className="rounded-lg border border-emerald-500/30 bg-emerald-950/30 px-3 py-2 text-sm text-emerald-200">
            {notice}
          </div>
        )}
        {error && (
          <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-sm text-rose-200">
            {error}
          </div>
        )}

        <form onSubmit={(e) => void handleRequestReset(e)} className="space-y-3">
          <div className="text-xs font-medium uppercase tracking-wider text-slate-400">
            Step 1: Request Reset Token
          </div>
          <input
            type="email"
            required
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            placeholder="Account email"
            className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
          />
          <button
            type="submit"
            disabled={submitting}
            className="w-full rounded-lg bg-slate-800 hover:bg-slate-700 px-4 py-2 text-sm font-medium text-slate-100 transition cursor-pointer"
          >
            Request Reset Token
          </button>
        </form>

        <form onSubmit={(e) => void handleCompleteReset(e)} className="space-y-3 border-t border-slate-800 pt-5">
          <div className="text-xs font-medium uppercase tracking-wider text-slate-400">
            Step 2: Apply Reset Token
          </div>
          <input
            type="text"
            required
            value={token}
            onChange={(e) => setToken(e.target.value)}
            placeholder="Paste reset token"
            className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
          />
          <input
            type="password"
            required
            minLength={8}
            value={newPassword}
            onChange={(e) => setNewPassword(e.target.value)}
            placeholder="New password (8+ chars, letter & digit)"
            className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
          />
          <button
            type="submit"
            disabled={submitting}
            className="w-full rounded-lg bg-indigo-600 hover:bg-indigo-500 px-4 py-2 text-sm font-medium text-white transition cursor-pointer"
          >
            Reset Password
          </button>
        </form>

        <div className="text-center text-xs text-slate-400">
          <Link to="/login" className="text-indigo-300 hover:text-indigo-200">
            Back to Sign In
          </Link>
        </div>
      </div>
    </div>
  );
}
