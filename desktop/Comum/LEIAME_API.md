# AcessoTI.Comum — API pública (para Quiosque, Agente e Ferramentas)

Namespace único: `AcessoTI.Comum`. C# 5, .NET Framework 4.8, sem NuGet. Compile os `.cs` de `Comum/`
junto com cada executável (ver `build.sh` / `build.bat`; já há linhas prontas para `Agente/` e `Ferramentas/`).
Referências: System, System.Core, System.Web.Extensions, System.Security, System.Management
(+ System.ServiceProcess / System.Configuration.Install no agente).

Regras gerais: nada aqui lança por falha de rede (HTTP devolve `Resposta.Status == 0`; o Firestore converte em
`ErroFirestore`). Tudo que vem do servidor/arquivo é validado (tipo errado = `null`). Nunca logar tokens.

## Início de todo processo
```csharp
Tls.Configurar();                                        // TLS 1.2 (3072)
Log.Iniciar(Path.Combine(Config.PastaLogs, "agente.log"), false);
```

## Config (Config.cs)
`ProjectId`, `ApiKey` (pública, nunca logar), `VersaoQuiosque`, `UrlSignUp`, `UrlRefresh`, `UrlFirestore`,
`EntropiaDpapi`, `MutexIdentidade` (`Global\AcessoTI_Identidade`), `MutexFila` (`Global\AcessoTI_Fila`),
`MutexQuiosque`, `LimiteFila` (1000), `TimeoutHttpMs` (8000).
`PastaBase` (padrão `C:\ProgramData\AcessoTI`; settable / env `ACESSOTI_PASTA_BASE` para testes),
`PastaFila`, `PastaLogs`, `ArquivoIdentidade`, `PastaPrograma` (pasta do exe), `ArquivoChavePublica`.
A versão do agente deve ser uma constante no próprio Agente.

## Log (Log.cs)
`Iniciar(arquivo, tambemConsole)`, `Info/Aviso/Erro(msg[, ex])`, `Sanitizar(texto)`.
Rotação 1 MB × 3 (`.1`..`.3`). Toda linha passa por `Sanitizar` (JWT, Bearer, `*token*=`, `key=`, `AIza...`).

## Json (Json.cs) — JavaScriptSerializer
`Serializar(obj)`, `Desserializar(txt)` (FormatException), `DesserializarObjeto(txt)` (null se não for objeto),
acessores tolerantes: `Obj(o)`, `Obj(d,k)`, `Lista(o)`, `Lista(d,k)`, `Str`, `Bool`, `Num`, `ComoDouble`, `ComoLong`.

## Http (Http.cs)
```csharp
interface IHttp { Resposta Enviar(Requisicao r); }      // nunca lança; Status 0 = rede
class Requisicao { Metodo, Url, Corpo, ContentType, Cabecalhos, TimeoutMs }
class Resposta  { Status, Corpo, ErroRede, Sucesso }
class HttpReal : IHttp                                    // HttpWebRequest, só https, sem redirect, resposta ≤ 4 MB
static Conectividade.TemInternet(timeoutMs)               // TCP 8.8.8.8:53 / 1.1.1.1:53 em paralelo
```
Para o download de atualização (até 50 MB, binário) o Atualizador deve usar seu próprio HttpWebRequest
(o `HttpReal` é para JSON e limita a 4 MB).

## Trava (Trava.cs) e Arquivos (Arquivos.cs)
`using (Trava t = Trava.Adquirir(nome, timeoutMs)) { if (t.Adquirida) ... }` — Mutex nomeado com ACL para
Usuários autenticados (o serviço SYSTEM e o quiosque do usuário compartilham), AbandonedMutex = adquirido,
fallback para trava local se o SO recusar.
`Arquivos.GravarAtomico(caminho, bytes)`, `GravarTextoAtomico`, `CriarAtomico` (só se não existe), `LerTexto`.

## Identidade (Identidade.cs)
```csharp
interface IProtetor { byte[] Proteger(byte[]); byte[] Desproteger(byte[]); }   // ProtetorDpapi = LocalMachine + entropia
interface IProvedorToken { string ObterToken(); void TokenRejeitado(); }
var id = new GerenciadorIdentidade(http, new ProtetorDpapi(), Config.ArquivoIdentidade, null /*relógio*/);
bool ok = id.Garantir(podeCriar: true);   // carrega; se não houver/ não decifrar → signUp anônimo + salva
id.Uid; id.CriadaAgora; id.Carregada; id.ObterToken();   // refresh automático se faltar < 5 min
```
- Mutex `Global\AcessoTI_Identidade` na criação. Só cria se conseguir gravar na pasta (o quiosque, como
  usuário comum, não cria: espera o agente). **O agente deve chamar `Garantir(true)` na instalação/início.**
- Refresh 400 `USER_NOT_FOUND`/`INVALID_REFRESH_TOKEN` → descarta e o próximo `Garantir(true)` recria.
  `USER_DISABLED` não recria.

## Firestore (Firestore.cs)
```csharp
var fs = new ClienteFirestore(http, id /*IProvedorToken*/, Config.ProjectId, Config.TimeoutHttpMs);
Documento d = fs.Get("equipamentos/abc");                // null se 404
fs.Patch("dispositivos/" + uid, campos, mascara, exigirExistente: true);
fs.CriarDocumento("dispositivos", uid, campos);         // ErroFirestore(JaExiste) se existir
fs.Commit(writes);                                       // atômico; "update.name" relativo é resolvido
ClienteFirestore.WriteCriar(caminho, campos)             // currentDocument.exists=false
ClienteFirestore.WriteAtualizar(caminho, campos, exigirExistente, substituirTudo)
HoraServidor.Valor                                       // valor de campo → updateTransforms REQUEST_TIME
ValorFirestore.Codificar/Decodificar/CodificarCampos/DecodificarCampos/FormatarTimestamp
ClienteFirestore.IdValido(id), CaminhoValido(caminho)
```
Valores .NET aceitos: string, bool, int/long, double/float/decimal, DateTime (UTC), IDictionary (map),
IEnumerable (array), null. Decodificados: string, long, double, bool, DateTime UTC, Dictionary, List<object>, null.
`Documento`: `Id`, `Nome`, `Campos`, `Texto(k)`, `Logico(k)`, `Numero(k)`, `Data(k)`, `ListaDe(k)`.
`ErroFirestore.Tipo`: `Rede`, `NaoAutorizado` (401), `Negado` (403), `Invalido` (400/4xx), `NaoEncontrado` (404),
`JaExiste` (409 ALREADY_EXISTS), `Servidor` (5xx, 429, 409 ABORTED), `RespostaInvalida`; `.Transitorio`.
Em 401 o cliente descarta o token, renova e repete uma vez.

## Dispositivo (Dispositivo.cs)
```csharp
var disp = new Dispositivo(fs, uid);
EstadoDispositivo e = disp.Garantir(SistemaInfo.Coletar(null, VersaoAgente, true)); // cria pendente se não existir
EstadoDispositivo e2 = disp.Ler();                       // null se não existe
disp.Atualizar(campos);                                  // heartbeat: só campos do dispositivo (filtrados/recortados)
e.StatusAprovacao ("pendente"|"aprovado"|"revogado"), e.EquipamentoId (só se aprovado e válido), e.EstaAprovado
Dispositivo.Filtrar(campos, permitirCriadoEm)            // whitelist camposDispositivoUpdate das regras
```

## Fila offline (FilaOffline.cs) — compartilhada quiosque/agente
A fila guarda **dados**, não o payload: o commit é montado no envio com `equipamento_id`/`status_aprovacao`
lidos de `dispositivos/{uid}` (uma leitura por drenagem).
```csharp
var fila = new FilaOffline(Config.PastaFila, Config.LimiteFila);
var item = new ItemFila { CriadoEmUtc = agora };
item.Movimentacoes.Add(new MovimentacaoFila(Guid.NewGuid().ToString("N"), campos)); // sem equipamento_id/dispositivo_uid/registrado_em
item.Uso = camposDeUso;                                  // opcional: status, usuario_atual, setor_atual, data_ultima_ativacao, mac_address
fila.Enfileirar(item);                                   // atômico, não espera mutex
var ctx = new ContextoEnvio { Uid = () => id.Uid, LerDispositivo = () => new Dispositivo(fs, id.Uid).Ler() };
ResultadoDrenagem r = fila.Drenar(fs, ctx, prazoUtc /*ou null*/[, somenteId]);
FilaOffline.MontarWrites(item, uid, equipamentoId, incluirUso) // usado também no envio online direto
fila.RegistrarEstadoEnviado(quandoUtc)                   // chamar após um commit online com uso
LocalizacaoFirestore.MontarItem(posicao)                 // item de localização
```
Regras: pendente → `Aguardando` (mantém, sem commit); revogado → `rejeitados\`; aprovado → envia.
Rede/5xx/401 → mantém e para; 409 → sucesso; 400/404/dados fora das regras → `rejeitados\`;
403 → se já tentado antes, `GET movimentacoes/{id}` (própria) confirma → sucesso; senão relê o dispositivo
(pendente → mantém, aprovado/revogado → rejeitados). Limite 1000 (localizações antigas saem primeiro).
Só o item de uso mais novo (e mais novo que o último enviado online) atualiza o equipamento.
O agente deve drenar a cada 5 min.

## Mac / SistemaInfo
`Mac.Obter()`, `Mac.Listar()`, `Mac.Escolher(lista)` (pura), `Mac.EscolherInterface`, `Normalizar`, `Valido`,
`IpLocal()`. `SistemaInfo.Hostname/SistemaOperacional/UsuarioAtual/UsuarioConsole (WTS, para o agente
como SYSTEM)/Disco/Ram/UptimeHoras/BateriaPct (-1 = sem)/TipoMaquina/Coletar(versaoQ, versaoA, usuarioDoConsole)/Recortar`.

## Assinatura / Versao
`Assinatura.Sha256Hex(bytes)`, `Sha256HexArquivo(path)`, `HexIgual(a,b)`,
`Verificar(dados, assinatura, chavePublicaXml)` (RSA PKCS#1 v1.5 SHA-256, chave ≥ 2048), `VerificarBase64`,
`Assinar(dados, chavePrivadaXml)` e `GerarChaves(bits, out priv, out pub)` (para Ferramentas/AssinarAtualizacao).
`Versao.Comparar(a,b)`, `Versao.Maior(nova, atual)` ("1.0.10" > "1.0.9").

## Localizacao
`Geo.DistanciaM` (haversine), `RegraLocalizacao(relogio).Avaliar(p)` (200 m / 60 min),
`ILeitorLocalizacao` + `LeitorLocalizacaoWindows` (GeoCoordinateWatcher por reflexão; roda na sessão do usuário,
não no serviço), `Posicao.Valida`, `LocalizacaoFirestore.Campos(p)` (os 5 campos das regras).
