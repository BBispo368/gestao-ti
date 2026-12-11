// Tela do quiosque (WinForms). Só apresentação: toda regra fica em LogicaQuiosque.
// Paridade com python/login_screen.py: tela cheia, sempre no topo, escura, cartão central,
// campos Nome Completo / Setor, botão LIBERAR, título clicável (10 cliques = bypass), rodapé PC | MAC.
using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using AcessoTI.Comum;

namespace AcessoTI.Quiosque
{
    public class TelaQuiosque : Form
    {
        private static readonly Color CorFundo = ColorTranslator.FromHtml("#0f172a");
        private static readonly Color CorCartao = ColorTranslator.FromHtml("#1e293b");
        private static readonly Color CorAzul = ColorTranslator.FromHtml("#3b82f6");
        private static readonly Color CorAzulHover = ColorTranslator.FromHtml("#2563eb");
        private static readonly Color CorLaranja = ColorTranslator.FromHtml("#f59e0b");
        private static readonly Color CorLaranjaHover = ColorTranslator.FromHtml("#d97706");
        private static readonly Color CorVerde = ColorTranslator.FromHtml("#10b981");
        private static readonly Color CorCinza = ColorTranslator.FromHtml("#94a3b8");
        private static readonly Color CorTexto = ColorTranslator.FromHtml("#f1f5f9");
        private static readonly Color CorCampo = ColorTranslator.FromHtml("#0f172a");

        private const string TextoBotao = "LIBERAR COMPUTADOR";
        private const string TextoBotaoOffline = "LIBERAR (OFFLINE)";

        private readonly LogicaQuiosque _logica;
        private readonly ContadorCliques _cliques;
        private readonly Panel _cartao;
        private readonly Label _titulo, _subtitulo, _rotNome, _rotSetor, _aviso, _codigo, _codigoTitulo, _codigoDica, _rodape;
        private readonly TextBox _nome, _setor;
        private readonly Button _botao;
        private readonly System.Windows.Forms.Timer _timerSplash;

        private bool _permitirFechar;
        private bool _ocupado;
        private bool _emergencia;
        private bool _splash = true;
        /// <summary>true depois de "ACESSO LIBERADO" (janela escondida); false enquanto bloqueia o PC.</summary>
        private bool _liberado;

        public TelaQuiosque(LogicaQuiosque logica)
        {
            _logica = logica;
            _cliques = new ContadorCliques(10, TimeSpan.FromSeconds(2), null);

            Text = "Sistema de Acesso - Gestão de Ativos";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen; // cobre todos os monitores
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = CorFundo;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;

            _cartao = new Panel();
            _cartao.Size = new Size(460, 700);
            _cartao.BackColor = CorCartao;
            Controls.Add(_cartao);

            _titulo = NovoRotulo("ACESSO TI", new Font("Segoe UI", 24f, FontStyle.Bold), CorTexto, 40, 50);
            _titulo.Cursor = Cursors.Hand;
            // MouseDown (e não Click): em cliques rápidos o 2º clique de um duplo-clique não gera Click.
            _titulo.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) TituloClicado(); };

            _subtitulo = NovoRotulo("Verificando conexão...", new Font("Segoe UI", 11f), CorCinza, 100, 44);

            _rotNome = NovoRotulo("Nome Completo", new Font("Segoe UI", 10f), CorCinza, 70, 160, 300, 22);
            _rotNome.TextAlign = ContentAlignment.MiddleLeft;
            _nome = NovoCampo(184);

            _rotSetor = NovoRotulo("Setor", new Font("Segoe UI", 10f), CorCinza, 70, 240, 300, 22);
            _rotSetor.TextAlign = ContentAlignment.MiddleLeft;
            _setor = NovoCampo(264);

            _botao = new Button();
            _botao.Text = TextoBotao;
            _botao.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            _botao.ForeColor = Color.White;
            _botao.BackColor = CorAzul;
            _botao.FlatStyle = FlatStyle.Flat;
            _botao.FlatAppearance.BorderSize = 0;
            _botao.FlatAppearance.MouseOverBackColor = CorAzulHover;
            _botao.Bounds = new Rectangle(70, 340, 300, 52);
            _botao.Cursor = Cursors.Hand;
            _botao.Click += BotaoClicado;
            _cartao.Controls.Add(_botao);
            AcceptButton = _botao;

            _aviso = NovoRotulo("", new Font("Segoe UI", 9.5f), CorLaranja, 404, 60);

            string host = logica != null ? logica.Hostname : SistemaInfo.Hostname();
            string mac = logica != null ? logica.Mac : "?";
            string ver = logica != null ? logica.Versao : Config.VersaoQuiosque;
            // Código do dispositivo (6 primeiros do uid): a TI digita no painel para aprovar.
            // Bloco grande no meio do cartão quando PENDENTE (antes ficava no rodapé e era
            // cortado na borda com escala de tela > 100%). Alturas folgadas para 125-150%.
            _codigoTitulo = NovoRotulo("CÓDIGO DO DISPOSITIVO", new Font("Segoe UI", 10f, FontStyle.Bold), CorLaranja, 470, 30);
            _codigo = NovoRotulo("", new Font("Consolas", 26f, FontStyle.Bold), CorLaranja, 502, 64);
            _codigoDica = NovoRotulo("Informe este código à TI para liberar este computador",
                new Font("Segoe UI", 9f), CorCinza, 568, 44);
            _rodape = NovoRotulo("PC: " + host + "  |  MAC: " + mac + "  |  v" + ver,
                new Font("Segoe UI", 8.5f), CorCinza, 630, 44);
            _codigoTitulo.Visible = false; _codigo.Visible = false; _codigoDica.Visible = false;
            _rodapeBase = _rodape.Text;

            MostrarCampos(false);

            if (_logica != null)
            {
                _logica.ModoAlterado += delegate() { NaUi(AtualizarModo); };
                _logica.BloqueioSolicitado += delegate() { NaUi(Bloquear); };
            }

            // Splash no máximo 5 s; depois mostra o formulário mesmo se o servidor ainda não respondeu.
            _timerSplash = new System.Windows.Forms.Timer();
            _timerSplash.Interval = 5500;
            _timerSplash.Tick += delegate(object s, EventArgs e) { _timerSplash.Stop(); SairSplash(); };

            Load += delegate(object s, EventArgs e) { Centralizar(); };
            Shown += delegate(object s, EventArgs e) { IniciarLogica(); };
            Resize += delegate(object s, EventArgs e) { Centralizar(); };
            Deactivate += delegate(object s, EventArgs e) { if (LogicaQuiosque.DeveReafirmarTopo(!_liberado, Visible)) { TopMost = true; BringToFront(); } };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate(object s, EventArgs e)
            {
                NaUi(delegate() { Bounds = SystemInformation.VirtualScreen; Centralizar(); });
            };
        }

        private string _rodapeBase = "";

        private Label NovoRotulo(string texto, Font fonte, Color cor, int y, int altura)
        {
            return NovoRotulo(texto, fonte, cor, 20, y, 420, altura);
        }

        private Label NovoRotulo(string texto, Font fonte, Color cor, int x, int y, int largura, int altura)
        {
            Label l = new Label();
            l.Text = texto;
            l.Font = fonte;
            l.ForeColor = cor;
            l.BackColor = Color.Transparent;
            l.TextAlign = ContentAlignment.MiddleCenter;
            l.AutoSize = false;
            l.Bounds = new Rectangle(x, y, largura, altura);
            _cartao.Controls.Add(l);
            return l;
        }

        private TextBox NovoCampo(int y)
        {
            TextBox t = new TextBox();
            t.Font = new Font("Segoe UI", 12.5f);
            t.BackColor = CorCampo;
            t.ForeColor = CorTexto;
            t.BorderStyle = BorderStyle.FixedSingle;
            t.MaxLength = 100;
            t.Bounds = new Rectangle(70, y, 300, 34);
            _cartao.Controls.Add(t);
            return t;
        }

        private void Centralizar()
        {
            Rectangle p = Screen.PrimaryScreen.Bounds;
            Rectangle v = SystemInformation.VirtualScreen;
            _cartao.Location = new Point(p.Left - v.Left + (p.Width - _cartao.Width) / 2,
                                         p.Top - v.Top + (p.Height - _cartao.Height) / 2);
        }

        private void NaUi(MethodInvoker m)
        {
            try
            {
                if (IsDisposed) return;
                if (InvokeRequired) BeginInvoke(m);
                else m();
            }
            catch (Exception ex) { Log.Erro("NaUi", ex); }
        }

        private void MostrarCampos(bool v)
        {
            _rotNome.Visible = v; _nome.Visible = v;
            _rotSetor.Visible = v; _setor.Visible = v;
            _botao.Visible = v;
        }

        // ---------------- ciclo de vida ----------------

        private void IniciarLogica()
        {
            if (_logica == null) { ModoEmergencia(); return; }
            _timerSplash.Start();
            Thread t = new Thread(delegate()
            {
                try { _logica.Inicializar(); }
                catch (Exception ex) { Log.Erro("Inicializar", ex); }
                NaUi(SairSplash);
                try { _logica.IniciarLacos(); } catch (Exception ex) { Log.Erro("IniciarLacos", ex); }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void SairSplash()
        {
            if (!_splash) { AtualizarModo(); return; }
            _splash = false;
            _timerSplash.Stop();
            MostrarCampos(true);
            AtualizarModo();
            try { _nome.Focus(); } catch { }
        }

        private void AtualizarModo()
        {
            if (_splash || _ocupado) return;
            if (_emergencia || _logica == null)
            {
                _titulo.Text = "ACESSO OFFLINE";
                _titulo.ForeColor = CorLaranja;
                _subtitulo.Text = "Identifique-se para liberar o uso";
                _subtitulo.ForeColor = CorCinza;
                EstiloBotao(TextoBotaoOffline, CorLaranja, CorLaranjaHover);
                _aviso.Text = "Falha interna do sistema de acesso. O computador pode ser liberado normalmente.";
                _aviso.ForeColor = CorLaranja;
                return;
            }
            ModoQuiosque m = _logica.Modo;
            string aviso = _logica.Aviso;
            if (m == ModoQuiosque.Offline)
            {
                _titulo.Text = "ACESSO OFFLINE";
                _titulo.ForeColor = CorLaranja;
                _subtitulo.Text = "Sem internet. Seus dados serão\nsincronizados depois.";
                _subtitulo.ForeColor = CorLaranja;
                EstiloBotao(TextoBotaoOffline, CorLaranja, CorLaranjaHover);
                _aviso.Text = "";
            }
            else
            {
                _titulo.Text = "ACESSO TI";
                _titulo.ForeColor = CorTexto;
                _subtitulo.Text = m == ModoQuiosque.Inicializando ? "Conectando ao servidor..." : "Identifique-se para liberar o uso";
                _subtitulo.ForeColor = CorCinza;
                EstiloBotao(TextoBotao, CorAzul, CorAzulHover);
                // Pendente: aviso discreto, comportamento offline (a lógica já enfileira).
                _aviso.Text = m == ModoQuiosque.Pendente ? (aviso ?? "Dispositivo aguardando aprovação da TI") : "";
                _aviso.ForeColor = CorCinza;
            }
            AtualizarCodigo(m);
        }

        /// <summary>Código do dispositivo: bloco grande quando PENDENTE (a TI usa para aprovar); senão discreto no rodapé.</summary>
        private void AtualizarCodigo(ModoQuiosque m)
        {
            if (_codigo == null || _logica == null) return;
            string cod = _logica.CodigoDispositivo;
            bool pendente = m == ModoQuiosque.Pendente && !string.IsNullOrEmpty(cod);
            _codigoTitulo.Visible = pendente;
            _codigo.Visible = pendente;
            _codigoDica.Visible = pendente;
            _codigo.Text = pendente ? EspacarCodigo(cod) : "";
            _rodape.Text = (!pendente && !string.IsNullOrEmpty(cod))
                ? _rodapeBase + "\r\nCódigo do dispositivo: " + cod
                : _rodapeBase;
        }

        /// <summary>"L3IK7M" → "L 3 I K 7 M": mais fácil de ler de longe e de ditar por telefone.</summary>
        internal static string EspacarCodigo(string cod)
        {
            if (string.IsNullOrEmpty(cod)) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < cod.Length; i++) { if (i > 0) sb.Append(' '); sb.Append(cod[i]); }
            return sb.ToString();
        }

        private void EstiloBotao(string texto, Color cor, Color hover)
        {
            _botao.Text = texto;
            _botao.BackColor = cor;
            _botao.FlatAppearance.MouseOverBackColor = hover;
            _botao.Enabled = true;
        }

        /// <summary>Erro fatal na UI/lógica: garante que o usuário consiga liberar o PC.</summary>
        public void ModoEmergencia()
        {
            NaUi(delegate()
            {
                _emergencia = true;
                _ocupado = false;
                _splash = false;
                MostrarCampos(true);
                AtualizarModo();
            });
        }

        // ---------------- login ----------------

        private void BotaoClicado(object sender, EventArgs e)
        {
            if (_ocupado) return;
            string nome = _nome.Text, setor = _setor.Text;
            if (LogicaQuiosque.Limpar(nome, 100).Length == 0) { _nome.Focus(); return; }
            if (LogicaQuiosque.Limpar(setor, 100).Length == 0) { _setor.Focus(); return; }
            _ocupado = true;
            _botao.Enabled = false;
            _botao.Text = "CONECTANDO...";

            if (_logica == null) { Liberar(); return; }

            int liberou = 0;
            // Válvula: se a rede travar, libera em 12 s mesmo assim (o login continua e cai na fila se falhar).
            System.Windows.Forms.Timer seguranca = new System.Windows.Forms.Timer();
            seguranca.Interval = 12000;
            seguranca.Tick += delegate(object s, EventArgs a)
            {
                seguranca.Stop(); seguranca.Dispose();
                if (Interlocked.Exchange(ref liberou, 1) == 0) { Log.Aviso("Login demorou; liberando por segurança"); Liberar(); }
            };
            seguranca.Start();

            Thread t = new Thread(delegate()
            {
                try { _logica.Login(nome, setor); }
                catch (Exception ex) { Log.Erro("Login: erro inesperado (liberando)", ex); }
                NaUi(delegate()
                {
                    try { seguranca.Stop(); seguranca.Dispose(); } catch { }
                    if (Interlocked.Exchange(ref liberou, 1) == 0) Liberar();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Liberar()
        {
            _botao.Text = "ACESSO LIBERADO!";
            _botao.BackColor = CorVerde;
            _botao.FlatAppearance.MouseOverBackColor = CorVerde;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 1000;
            t.Tick += delegate(object s, EventArgs e)
            {
                t.Stop(); t.Dispose();
                _nome.Text = "";
                _setor.Text = "";
                _ocupado = false;
                _liberado = true;
                Hide(); // continua rodando: drena a fila e monitora
                AtualizarModo();
            };
            t.Start();
        }

        private void Bloquear()
        {
            _liberado = false;
            _ocupado = false;
            _nome.Text = "";
            _setor.Text = "";
            _splash = false;
            MostrarCampos(true);
            AtualizarModo();
            Bounds = SystemInformation.VirtualScreen;
            Centralizar();
            Show();
            TopMost = true;
            BringToFront();
            Activate();
            try { _nome.Focus(); } catch { }
        }

        // ---------------- bypass ----------------

        private void TituloClicado()
        {
            if (!_cliques.Clicar()) return;
            _ocupado = true;
            MostrarCampos(false);
            _subtitulo.Text = "Encerrando...";
            Log.Info("Bypass: 10 cliques no título");
            Thread t = new Thread(delegate()
            {
                try { if (_logica != null) _logica.Bypass(LogicaQuiosque.PrazoBypassMs); }
                catch (Exception ex) { Log.Erro("Bypass", ex); }
                NaUi(Encerrar);
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Encerrar()
        {
            _permitirFechar = true;
            try { if (_logica != null) _logica.Parar(); } catch { }
            Close();
            Application.Exit();
        }

        // ---------------- não deixar fechar ----------------

        /// <summary>Bloqueado: minimizar (Win+M, Win+D, outro programa) restaura a janela e reafirma o topo.</summary>
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            try
            {
                if (LogicaQuiosque.DeveRestaurarJanela(!_liberado, Visible, WindowState == FormWindowState.Minimized))
                {
                    Log.Info("Quiosque: janela minimizada enquanto bloqueado; restaurando");
                    WindowState = FormWindowState.Normal;
                    Bounds = SystemInformation.VirtualScreen;
                    TopMost = true;
                    BringToFront();
                    Activate();
                }
            }
            catch (Exception ex) { Log.Erro("OnResize", ex); }
        }

        private static MotivoFechamento Motivo(CloseReason r)
        {
            switch (r)
            {
                case CloseReason.None: return MotivoFechamento.Nenhum;
                case CloseReason.UserClosing: return MotivoFechamento.Usuario;
                case CloseReason.WindowsShutDown: return MotivoFechamento.DesligamentoWindows;
                case CloseReason.TaskManagerClosing: return MotivoFechamento.GerenciadorTarefas;
                case CloseReason.ApplicationExitCall: return MotivoFechamento.ChamadaAplicacao;
                case CloseReason.FormOwnerClosing: return MotivoFechamento.DonoFechou;
                case CloseReason.MdiFormClosing: return MotivoFechamento.MdiPai;
                default: return MotivoFechamento.Outro;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Decisão em LogicaQuiosque.DecidirFechamento: usuário → cancela; desligar/logoff do Windows → passa
            // (nunca segurar o desligamento); outro motivo com o PC bloqueado → passa, mas registra 'bypass'.
            AcaoFechamento a = LogicaQuiosque.DecidirFechamento(Motivo(e.CloseReason), !_liberado, _permitirFechar);
            if (a == AcaoFechamento.Cancelar) { e.Cancel = true; return; }
            if (a == AcaoFechamento.PermitirERegistrar)
            {
                _permitirFechar = true; // registra uma vez só
                try
                {
                    if (_logica != null) _logica.RegistrarEncerramentoSemLiberacao(e.CloseReason.ToString(), LogicaQuiosque.PrazoEncerramentoMs);
                    else Log.Aviso("Quiosque: encerrado por " + e.CloseReason + " sem liberação (sem lógica para registrar)");
                }
                catch (Exception ex) { Log.Erro("Registro do encerramento falhou", ex); }
                try { if (_logica != null) _logica.Parar(); } catch { }
            }
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Alt | Keys.F4)) return true;
            if (keyData == Keys.Escape) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: fora do Alt+Tab
                return cp;
            }
        }
    }
}
