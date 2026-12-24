import { NavLink, Outlet, useNavigate } from 'react-router-dom';
import {
  Layers,
  Activity,
  FolderKanban,
  Settings,
  PlusSquare,
  LogOut,
  LayoutDashboard,
  CreditCard,
  Users,
  KeyRound,
  ShieldCheck,
  FlaskConical,
} from 'lucide-react';
import { useAuth } from '../../app/providers/AuthProvider';

const navItems = [
  { to: '/', label: 'Dashboard', icon: LayoutDashboard, ready: true },
  { to: '/projects', label: 'My Projects', icon: FolderKanban, ready: true },
  { to: '/new', label: 'New Reconstruction', icon: PlusSquare, ready: true },
  { to: '/v2', label: 'V2', icon: FlaskConical, ready: true, badge: 'NEW' },
  { to: '/teams', label: 'Teams & Reviews', icon: Users, ready: true },
  { to: '/billing', label: 'Billing & Usage', icon: CreditCard, ready: true },
  { to: '/developer', label: 'API Keys & Docs', icon: KeyRound, ready: true },
  { to: '/admin', label: 'Admin Portal', icon: ShieldCheck, ready: true, adminOnly: true },
  { to: '/system', label: 'System Health', icon: Activity, ready: true },
  { to: '/settings', label: 'Profile & Settings', icon: Settings, ready: true },
];

export function AppLayout() {
  const { user, logout } = useAuth();
  const navigate = useNavigate();

  async function handleLogout() {
    await logout();
    navigate('/login', { replace: true });
  }

  return (
    <div className="min-h-screen flex bg-slate-950 text-slate-100">
      <aside className="w-64 border-r border-slate-800 bg-slate-900/60 flex flex-col">
        <div className="px-5 py-5 border-b border-slate-800 flex items-center gap-3">
          <div className="h-9 w-9 rounded-lg bg-indigo-500/20 border border-indigo-400/30 flex items-center justify-center text-indigo-300">
            <Layers className="h-5 w-5" />
          </div>
          <div>
            <div className="font-semibold tracking-tight text-slate-100">PaperRebuild AI</div>
            <div className="text-xs text-slate-400">Commercial Platform</div>
          </div>
        </div>

        <nav className="flex-1 p-3 space-y-1">
          {navItems
            .filter((item) => !('adminOnly' in item && item.adminOnly) || user?.platformRole === 'Admin')
            .map((item) => {
            const Icon = item.icon;
            return (
              <NavLink
                key={item.to}
                to={item.to}
                end={item.to === '/'}
                className={({ isActive }) =>
                  `flex items-center justify-between px-3 py-2.5 rounded-lg text-sm transition ${
                    isActive
                      ? 'bg-indigo-500/15 text-indigo-200 border border-indigo-500/30'
                      : 'text-slate-300 hover:bg-slate-800/70'
                  }`
                }
              >
                <span className="flex items-center gap-2.5">
                  <Icon className="h-4 w-4" />
                  {item.label}
                </span>
                {'badge' in item && item.badge && (
                  <span className="text-[10px] uppercase tracking-wider px-1.5 py-0.5 rounded bg-emerald-500/15 text-emerald-300 border border-emerald-500/30">
                    {item.badge}
                  </span>
                )}
                {!item.ready && (
                  <span className="text-[10px] uppercase tracking-wider px-1.5 py-0.5 rounded bg-slate-800 text-slate-400">
                    Soon
                  </span>
                )}
              </NavLink>
            );
          })}
        </nav>

        <div className="p-4 border-t border-slate-800 text-xs text-slate-400">
          Original-pixel evidence preservation enabled by design.
        </div>
      </aside>

      <div className="flex-1 flex flex-col min-w-0">
        <header className="h-14 border-b border-slate-800 px-6 flex items-center justify-between bg-slate-900/30">
          <div className="text-sm text-slate-300">
            Document Fragment Reconstruction Platform
          </div>
          <div className="flex items-center gap-3">
            {user && (
              <span className="text-xs text-slate-300">
                {user.displayName ? `${user.displayName} (${user.email})` : user.email}
              </span>
            )}
            <button
              type="button"
              onClick={() => void handleLogout()}
              className="inline-flex items-center gap-1.5 text-xs px-2.5 py-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 transition cursor-pointer"
            >
              <LogOut className="h-3.5 w-3.5" />
              Sign Out
            </button>
          </div>
        </header>

        <main className="flex-1 p-6 overflow-y-auto">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
