// ============================================================
//  scanner.js — Leitor de código de barras pela câmera
// ------------------------------------------------------------
//  Usa a biblioteca gratuita html5-qrcode (licença Apache 2.0),
//  carregada no celulares.html por uma tag <script>. Ela cria a
//  variável global "Html5Qrcode", que usamos aqui.
//
//  Uso (em outro arquivo):
//     const valor = await abrirLeitor({ titulo: 'IMEI 1', validar });
//  A função devolve o texto lido, ou null se o usuário cancelar.
// ============================================================

// Elementos da tela do leitor (definidos no celulares.html).
const overlay     = document.getElementById('leitorOverlay');
const tituloEl    = document.getElementById('leitorTitulo');
const avisoEl     = document.getElementById('leitorAviso');
const btnLanterna = document.getElementById('btnLanterna');
const btnFechar   = document.getElementById('btnFecharLeitor');

let leitor = null;          // instância do Html5Qrcode enquanto a câmera está ligada
let lanternaLigada = false;
let resolverAtual = null;   // função que "entrega" o resultado para quem chamou abrirLeitor

/**
 * Formatos que vamos procurar. Limitar a lista deixa a leitura mais rápida
 * e evita falsos positivos.
 *  - CODE_128: o mais comum para IMEI e número de série em caixas e no *#06#.
 *  - CODE_39 / EAN_13: aparecem em algumas etiquetas.
 *  - QR_CODE / DATA_MATRIX: etiquetas de patrimônio e algumas caixas novas.
 */
function formatosSuportados() {
  const F = window.Html5QrcodeSupportedFormats;
  return [F.CODE_128, F.CODE_39, F.EAN_13, F.QR_CODE, F.DATA_MATRIX];
}

/**
 * Tamanho da "janela" de leitura. Código de barras é largo e baixo,
 * então usamos um retângulo de 90% da largura por 40% da altura.
 */
function janelaDeLeitura(larguraVideo, alturaVideo) {
  return {
    width:  Math.floor(larguraVideo * 0.9),
    height: Math.floor(Math.min(alturaVideo * 0.4, larguraVideo * 0.5))
  };
}

/**
 * Abre o leitor em tela cheia e espera um código válido.
 * @param {object}   opcoes
 * @param {string}   opcoes.titulo   Texto no topo (ex.: "Ler IMEI 1").
 * @param {function} opcoes.validar  Recebe o texto lido e devolve
 *                   { ok: true, valor } ou { ok: false, aviso }.
 *                   Se não for ok, mostramos o aviso e continuamos lendo.
 */
export function abrirLeitor({ titulo, validar = (t) => ({ ok: true, valor: t }) }) {
  return new Promise(async (resolve) => {
    resolverAtual = resolve;
    tituloEl.textContent = titulo;
    mostrarAviso('Aponte para o código de barras. Afaste ou aproxime até focar.', 'info');
    btnLanterna.hidden = true;
    overlay.classList.add('open');

    let ultimoLido = '';
    leitor = new window.Html5Qrcode('leitorVideo', {
      formatsToSupport: formatosSuportados(),
      verbose: false,
      // Usa o leitor nativo do Android (BarcodeDetector) quando existir:
      // é bem mais rápido para código de barras 1D.
      experimentalFeatures: { useBarCodeDetectorIfSupported: true }
    });

    // Chamado a cada código encontrado (várias vezes por segundo).
    const aoLer = (texto) => {
      const r = validar(texto);
      if (r.ok) {
        if (navigator.vibrate) navigator.vibrate(120);   // retorno tátil no celular
        fecharLeitor(r.valor);
      } else if (texto !== ultimoLido) {
        // Só atualiza o aviso quando muda o código, para não piscar.
        ultimoLido = texto;
        mostrarAviso(`Lido: ${texto}\n⚠️ ${r.aviso}`, 'erro');
      }
    };

    try {
      await leitor.start(
        { facingMode: 'environment' },        // câmera traseira
        { fps: 10, qrbox: janelaDeLeitura },
        aoLer,
        () => {}                              // "nenhum código neste quadro": ignoramos
      );
      prepararLanterna();
    } catch (erro) {
      console.error('Erro ao abrir câmera:', erro);
      mostrarAviso(mensagemErroCamera(erro), 'erro');
    }
  });
}

/**
 * Mostra o botão de lanterna só se o aparelho suportar.
 * Nem todo celular/navegador permite controlar o flash pela web
 * (iPhone, por exemplo, não permite).
 */
function prepararLanterna() {
  try {
    const lanterna = leitor.getRunningTrackCameraCapabilities().torchFeature();
    if (lanterna.isSupported()) {
      lanternaLigada = false;
      btnLanterna.hidden = false;
      btnLanterna.classList.remove('ativo');
      btnLanterna.onclick = async () => {
        lanternaLigada = !lanternaLigada;
        await lanterna.apply(lanternaLigada);
        btnLanterna.classList.toggle('ativo', lanternaLigada);
      };
    }
  } catch (e) {
    // Versões/navegadores sem esse recurso: simplesmente não mostramos o botão.
    btnLanterna.hidden = true;
  }
}

/** Traduz os erros mais comuns da câmera para português. */
function mensagemErroCamera(erro) {
  const msg = String(erro?.name || erro?.message || erro);
  if (!window.isSecureContext) {
    return 'A câmera só funciona em HTTPS. Abra o sistema pelo endereço do Firebase Hosting.';
  }
  if (msg.includes('NotAllowed') || msg.includes('Permission')) {
    return 'Permissão da câmera negada. Libere a câmera nas configurações do navegador para este site.';
  }
  if (msg.includes('NotFound')) return 'Nenhuma câmera encontrada neste aparelho.';
  if (msg.includes('NotReadable')) return 'A câmera está em uso por outro aplicativo. Feche-o e tente de novo.';
  return `Não foi possível abrir a câmera (${msg}).`;
}

function mostrarAviso(texto, tipo) {
  avisoEl.textContent = texto;
  avisoEl.className = `leitor-aviso ${tipo}`;
}

/**
 * Desliga a câmera (importante: senão a luz da câmera fica acesa
 * e a bateria acaba) e devolve o resultado para quem chamou.
 */
async function fecharLeitor(valor = null) {
  overlay.classList.remove('open');
  if (leitor) {
    try {
      if (leitor.isScanning) await leitor.stop();
      leitor.clear();
    } catch (e) { console.warn('Erro ao parar câmera:', e); }
    leitor = null;
  }
  if (resolverAtual) {
    resolverAtual(valor);
    resolverAtual = null;
  }
}

btnFechar.addEventListener('click', () => fecharLeitor(null));
