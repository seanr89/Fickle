import { useCallback, useEffect, useState } from 'react';
import {
  Flag,
  History,
  KeyRound,
  LayoutGrid,
  LogIn,
  LogOut,
  UserCircle2,
} from 'lucide-react';
import { api, ApiError, setUnauthorizedHandler } from './api/client';
import type { AuthUser, Role } from './api/types';
import { RoleBadge } from './components/Badges';
import { useRouter } from './lib/router';
import { ApiKeysPage } from './pages/ApiKeysPage';
import { AuditPage } from './pages/AuditPage';
import { MatrixPage } from './pages/MatrixPage';

const DEV_PERSONAS: ReadonlyArray<{ label: string; email: string; role: Role }> = [
  { label: 'Alex (Admin)', email: 'admin@fickle.local', role: 'Admin' },
  { label: 'Sam (Editor)', email: 'editor@fickle.local', role: 'Editor' },
  { label: 'Pat (Viewer)', email: 'viewer@fickle.local', role: 'Viewer' },
];

export function App() {
  const { route, navigate } = useRouter();
  const [user, setUser] = useState<AuthUser | null>(null);
  const [authLoading, setAuthLoading] = useState(true);
  const [authError, setAuthError] = useState<string | null>(null);
  const [switchingPersona, setSwitchingPersona] = useState(false);

  const loadSession = useCallback(async () => {
    setAuthLoading(true);
    setAuthError(null);
    try {
      const me = await api.auth.me();
      setUser(me);
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        setUser(null);
      } else {
        setAuthError(
          err instanceof ApiError
            ? err.detail || err.title
            : 'Unable to reach FlagService API.',
        );
      }
    } finally {
      setAuthLoading(false);
    }
  }, []);

  useEffect(() => {
    setUnauthorizedHandler(() => {
      setUser(null);
    });
    void loadSession();
    return () => setUnauthorizedHandler(null);
  }, [loadSession]);

  const handleDevLogin = async (email: string, role: Role) => {
    setSwitchingPersona(true);
    setAuthError(null);
    try {
      const loggedIn = await api.auth.devLogin({ email, role });
      setUser(loggedIn);
    } catch (err) {
      setAuthError(
        err instanceof ApiError
          ? err.detail || err.title
          : 'Dev persona sign-in is unavailable.',
      );
    } finally {
      setSwitchingPersona(false);
    }
  };

  const handleLogout = async () => {
    try {
      await api.auth.logout();
    } finally {
      setUser(null);
    }
  };

  const handleNavigateAudit = (key?: string, envSlug?: string) => {
    const qs = new URLSearchParams();
    if (envSlug) qs.set('env', envSlug);
    if (key) qs.set('key', key);
    const query = qs.toString();
    navigate(`/audit${query ? `?${query}` : ''}`);
  };

  if (authLoading) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-slate-50">
        <div className="text-sm font-medium text-slate-500">Loading Fickle...</div>
      </div>
    );
  }

  if (!user) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-slate-50 p-4">
        <div className="w-full max-w-md rounded-2xl border border-slate-200 bg-white p-8 shadow-sm">
          <div className="flex items-center gap-3">
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-indigo-600 text-white shadow-xs">
              <Flag className="h-5 w-5" aria-hidden="true" />
            </div>
            <div>
              <h1 className="text-xl font-bold tracking-tight text-slate-900">Fickle</h1>
              <p className="text-xs text-slate-500">Feature Flags &amp; Config Control Plane</p>
            </div>
          </div>

          <p className="mt-6 text-sm text-slate-600">
            Sign in to manage feature toggles, environment overrides, immutable audit history, and
            SDK API keys.
          </p>

          {authError && (
            <div
              className="mt-4 rounded-lg border border-rose-200 bg-rose-50 px-3.5 py-2.5 text-xs font-medium text-rose-800"
              role="alert"
            >
              {authError}
            </div>
          )}

          <a
            href={api.auth.getLoginUrl(route.pathname + route.search)}
            className="mt-6 flex w-full items-center justify-center gap-2 rounded-lg bg-indigo-600 px-4 py-2.5 text-sm font-semibold text-white shadow-xs hover:bg-indigo-700"
          >
            <LogIn className="h-4 w-4" aria-hidden="true" />
            Sign in with SSO
          </a>

          <div className="mt-6 border-t border-slate-200 pt-5">
            <p className="mb-2.5 text-xs font-semibold uppercase tracking-wide text-slate-400">
              Local Development Personas
            </p>
            <div className="space-y-2">
              {DEV_PERSONAS.map((persona) => (
                <button
                  key={persona.email}
                  type="button"
                  disabled={switchingPersona}
                  onClick={() => void handleDevLogin(persona.email, persona.role)}
                  className="flex w-full items-center justify-between rounded-lg border border-slate-200 bg-slate-50 px-3.5 py-2 text-left text-sm transition-colors hover:border-indigo-200 hover:bg-indigo-50/60 disabled:opacity-50"
                >
                  <div>
                    <div className="font-medium text-slate-900">{persona.label}</div>
                    <div className="font-mono text-xs text-slate-500">{persona.email}</div>
                  </div>
                  <RoleBadge role={persona.role} />
                </button>
              ))}
            </div>
          </div>
        </div>
      </div>
    );
  }

  const activePath = route.pathname.startsWith('/audit')
    ? '/audit'
    : route.pathname.startsWith('/api-keys')
      ? '/api-keys'
      : '/';

  const navItems = [
    { path: '/', label: 'Matrix', icon: LayoutGrid },
    { path: '/audit', label: 'Audit Log', icon: History },
    { path: '/api-keys', label: 'API Keys', icon: KeyRound },
  ];

  return (
    <div className="min-h-screen bg-slate-50">
      {/* Top Navigation Shell */}
      <header className="sticky top-0 z-40 border-b border-slate-200 bg-white/95 backdrop-blur">
        <div className="mx-auto flex h-16 max-w-[1600px] items-center justify-between gap-4 px-4 sm:px-6">
          <div className="flex items-center gap-6">
            <a
              href="/"
              onClick={(e) => {
                e.preventDefault();
                navigate('/');
              }}
              className="flex items-center gap-2.5"
            >
              <div className="flex h-8 w-8 items-center justify-center rounded-lg bg-indigo-600 text-white shadow-xs">
                <Flag className="h-4 w-4" aria-hidden="true" />
              </div>
              <span className="text-base font-bold tracking-tight text-slate-900">Fickle</span>
            </a>

            <nav className="flex items-center gap-1" aria-label="Primary navigation">
              {navItems.map((item) => {
                const Icon = item.icon;
                const isActive = activePath === item.path;
                return (
                  <a
                    key={item.path}
                    href={item.path}
                    onClick={(e) => {
                      e.preventDefault();
                      navigate(item.path);
                    }}
                    aria-current={isActive ? 'page' : undefined}
                    className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-sm font-medium transition-colors ${
                      isActive
                        ? 'bg-indigo-50 text-indigo-700'
                        : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
                    }`}
                  >
                    <Icon className="h-4 w-4" aria-hidden="true" />
                    <span className="hidden sm:inline">{item.label}</span>
                  </a>
                );
              })}
            </nav>
          </div>

          <div className="flex items-center gap-3">
            {user.authDisabled && (
              <span className="inline-flex items-center rounded-full border border-emerald-200 bg-emerald-50 px-2.5 py-1 text-[11px] font-semibold tracking-wide text-emerald-700">
                Open Access
              </span>
            )}

            {!user.authDisabled && user.devAuthEnabled && (
              <div className="hidden items-center gap-1.5 rounded-lg border border-amber-200 bg-amber-50 px-2 py-1 md:flex">
                <span className="text-[10px] font-semibold uppercase tracking-wide text-amber-800">
                  Dev Persona
                </span>
                <select
                  aria-label="Switch development persona"
                  value={user.role}
                  disabled={switchingPersona}
                  onChange={(e) => {
                    const selected = DEV_PERSONAS.find((p) => p.role === e.target.value);
                    if (selected) {
                      void handleDevLogin(selected.email, selected.role);
                    }
                  }}
                  className="rounded border border-amber-200 bg-white px-2 py-0.5 text-xs font-medium text-slate-800 focus:border-indigo-500 focus:outline-none"
                >
                  {DEV_PERSONAS.map((persona) => (
                    <option key={persona.role} value={persona.role}>
                      {persona.role}
                    </option>
                  ))}
                </select>
              </div>
            )}

            <div className="flex items-center gap-2 rounded-full border border-slate-200 bg-slate-50 py-1 pr-2.5 pl-1.5">
              <UserCircle2 className="h-5 w-5 text-slate-400" aria-hidden="true" />
              <span className="hidden max-w-[180px] truncate text-xs font-medium text-slate-700 sm:inline">
                {user.email}
              </span>
              <RoleBadge role={user.role} />
            </div>

            {!user.authDisabled && (
              <button
                type="button"
                onClick={() => void handleLogout()}
                title="Sign out"
                aria-label="Sign out"
                className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs font-medium text-slate-600 hover:bg-slate-50 hover:text-slate-900"
              >
                <LogOut className="h-3.5 w-3.5" aria-hidden="true" />
                <span className="hidden sm:inline">Sign out</span>
              </button>
            )}
          </div>
        </div>
      </header>

      {/* Main Content */}
      <main className="mx-auto max-w-[1600px] px-4 py-6 sm:px-6">
        {activePath === '/' && (
          <MatrixPage userRole={user.role} onNavigateAudit={handleNavigateAudit} />
        )}
        {activePath === '/audit' && (
          <AuditPage
            userRole={user.role}
            search={route.search}
            onUpdateSearch={(nextSearch) => navigate(`/audit${nextSearch}`, { replace: true })}
          />
        )}
        {activePath === '/api-keys' && <ApiKeysPage userRole={user.role} />}
      </main>
    </div>
  );
}

export default App;
