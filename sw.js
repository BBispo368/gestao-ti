// ============================================================
//  sw.js — Service Worker do PWA
// ------------------------------------------------------------
//  O service worker é um script que o navegador roda "por trás"
//  do site. Ele é obrigatório para o app poder ser instalado e
//  serve de intermediário entre a página e a internet.
//
//  Estratégia usada: "rede primeiro, cache como reserva".
//   - Com internet: busca sempre a versão mais nova do arquivo
//     (assim você vê as atualizações logo após o deploy) e guarda
//     uma cópia.
//   - Sem internet: entrega a cópia guardada, para a tela abrir.
//  Dados do Firestore NÃO passam por aqui (são de outro domínio).
// ============================================================

// Mude a versão quando quiser forçar a limpeza do cache antigo.
const CACHE = 'inventario-ti-v6';

// Arquivos básicos guardados já na instalação.
const ARQUIVOS_BASE = [
  'celulares.html',
  'responsaveis.html',
  'etiquetas.html',
  'importar.html',
  'linhas.html',
  'login.html',
  'css/style.css',
  'css/mobile.css',
  'js/firebase-config.js',
  'js/auth.js',
  'js/celulares/celulares.js',
  'js/celulares/imei.js',
  'js/celulares/scanner.js',
  'js/celulares/comum.js',
  'js/celulares/documentos.js',
  'js/celulares/vinculos.js',
  'js/celulares/responsaveis.js',
  'js/celulares/termo.js',
  'js/celulares/etiquetas.js',
  'js/celulares/importacao.js',
  'js/celulares/importar.js',
  'js/celulares/linhas.js',
  'img/app_logo.png',
  'img/icon-192.png'
];

// 1. Instalação: baixa e guarda os arquivos básicos.
self.addEventListener('install', (evento) => {
  evento.waitUntil(caches.open(CACHE).then((c) => c.addAll(ARQUIVOS_BASE)));
  self.skipWaiting();   // ativa a versão nova sem esperar fechar as abas
});

// 2. Ativação: apaga caches de versões antigas.
self.addEventListener('activate', (evento) => {
  evento.waitUntil(
    caches.keys().then((nomes) =>
      Promise.all(nomes.filter((n) => n !== CACHE).map((n) => caches.delete(n)))
    )
  );
  self.clients.claim();
});

// 3. Cada requisição da página passa por aqui.
self.addEventListener('fetch', (evento) => {
  const req = evento.request;
  // Só tratamos leituras (GET) do nosso próprio site. O resto segue normal.
  if (req.method !== 'GET' || new URL(req.url).origin !== self.location.origin) return;

  evento.respondWith(
    fetch(req)
      .then((resposta) => {
        const copia = resposta.clone();
        if (resposta.ok) caches.open(CACHE).then((c) => c.put(req, copia));
        return resposta;
      })
      .catch(() => caches.match(req, { ignoreSearch: true }))
  );
});
