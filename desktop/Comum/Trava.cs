// Mutex nomeado entre processos (quiosque na sessão do usuário x agente como LocalSystem).
// - Cria com ACL que permite a "Usuários autenticados" sincronizar; sem isso o mutex criado pelo
//   serviço (SYSTEM) não abre no processo do usuário (UnauthorizedAccessException).
// - AbandonedMutexException (dono morreu) = adquirido.
// - Se o SO não suportar (ou acesso negado), cai para uma trava só do processo: nunca trava o programa.
using System;
using System.Collections.Generic;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace AcessoTI.Comum
{
    public sealed class Trava : IDisposable
    {
        private static readonly Dictionary<string, object> _locais = new Dictionary<string, object>();

        private Mutex _mutex;
        private object _local;
        private bool _adquirida;

        public bool Adquirida { get { return _adquirida; } }

        private Trava() { }

        /// <summary>Tenta adquirir em até timeoutMs (0 = não espera). Sempre usar com using e conferir Adquirida.</summary>
        public static Trava Adquirir(string nome, int timeoutMs)
        {
            Trava t = new Trava();
            lock (_locais)
            {
                if (!_locais.TryGetValue(nome, out t._local)) { t._local = new object(); _locais[nome] = t._local; }
            }
            // Trava local primeiro: protege threads do mesmo processo mesmo se o mutex do SO falhar.
            if (!Monitor.TryEnter(t._local, timeoutMs)) return t;
            try
            {
                t._mutex = Abrir(nome);
                if (t._mutex != null)
                {
                    try { t._adquirida = t._mutex.WaitOne(timeoutMs); }
                    catch (AbandonedMutexException) { t._adquirida = true; }
                    if (!t._adquirida) { t._mutex.Dispose(); t._mutex = null; }
                }
                else
                {
                    t._adquirida = true; // sem mutex do SO: vale só a trava local
                }
            }
            catch (Exception ex)
            {
                Log.Aviso("Mutex " + nome + " indisponível (" + ex.GetType().Name + "); usando trava local");
                if (t._mutex != null) { try { t._mutex.Dispose(); } catch { } t._mutex = null; }
                t._adquirida = true;
            }
            if (!t._adquirida) Monitor.Exit(t._local);
            return t;
        }

        private static Mutex Abrir(string nome)
        {
            bool criado;
            try
            {
                MutexSecurity sec = new MutexSecurity();
                sec.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
                sec.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    MutexRights.FullControl, AccessControlType.Allow));
                return new Mutex(false, nome, out criado, sec);
            }
            catch (UnauthorizedAccessException)
            {
                // Já existe e foi criado por outro usuário: abrir só com os direitos necessários.
                return Mutex.OpenExisting(nome, MutexRights.Synchronize | MutexRights.Modify);
            }
            catch (NotImplementedException)
            {
                return new Mutex(false, nome, out criado);
            }
            catch (NotSupportedException)
            {
                return new Mutex(false, nome, out criado);
            }
        }

        public void Dispose()
        {
            if (!_adquirida) return;
            _adquirida = false;
            if (_mutex != null)
            {
                try { _mutex.ReleaseMutex(); } catch { }
                try { _mutex.Dispose(); } catch { }
                _mutex = null;
            }
            try { Monitor.Exit(_local); } catch { }
        }
    }
}
