# coh3-builds

Site público de build orders de Company of Heroes 3 (`https://coh3builds.com`): o visitante navega, personaliza e
compartilha builds, e um **alarme com voz** roda no navegador dele durante a partida, falando cada passo alguns
segundos antes da hora. Contas (login próprio) publicam builds; likes destacam os melhores; um build pode ser
**importado de um replay** (`.rec`). Sem Claude, sem ler nada do PC do visitante.

## Estrutura da solução

```
Coh3Builds.sln
src/
  Coh3Builds.GameData/   dados do jogo: índice de blueprints e catálogos do coh3-data (BlueprintLookup/),
                         retratos lidos do jogo instalado (GameAssets/), JSON do replay-cli (Replay/, Parsing/),
                         build order por jogador de um replay (Preprocessing/ReplayBuildOrder) e o vocabulário
                         fixo das escolhas (Builds/BuildChoices)
  Coh3Builds.Site/       o site: ASP.NET minimal API + página estática em wwwroot/
tests/
  Coh3Builds.GameData.Tests/
  Coh3Builds.Site.Tests/
tools/replay-cli/        CLI mínimo em Rust (fora do .sln) que roda `vault::Replay::from_bytes` e imprime o
                         Replay inteiro em JSON no stdout — o que o `SubprocessReplayParser` chama
alarm-builds/            builds de base (versionados, sem dado de jogador)
```

## Como rodar

- `dotnet build` / `dotnet test` na raiz (os testes do Firestore só rodam com o emulador; sem ele ficam ignorados).
- Site: `dotnet run --project src/Coh3Builds.Site` e abrir `http://127.0.0.1:5180` (preview `coh3-build-site` em
  `.claude/launch.json`). Local: SQLite em `%LOCALAPPDATA%\coh3-scout\build-site.db` (`Site:DatabasePath`), catálogo
  baixado do `coh3-data` na 1ª vez (~230 MB, cache em `%LOCALAPPDATA%\coh3-scout\`) e retratos do jogo instalado.
  **O nome da pasta `coh3-scout` é de propósito**: é onde o cache e o banco local já estão (o projeto nasceu dentro
  de outro repositório); não trocar sem migrar os dados.
- Importar replay localmente: `cd tools/replay-cli && cargo build --release` (o site procura
  `tools/replay-cli/target/release/replay-cli(.exe)` subindo até achar `Coh3Builds.sln`, ou `Site:ReplayCli`).
- `.rec` está no `.gitignore`: nunca commitar replay de outra pessoa.

## Build site (`src/Coh3Builds.Site`)

Página estática sem build (`wwwroot/`: `app.js` lista/build/editor, `alarm.js` o alarme, `ticker.js` o worker, `theme.js` o tema),
servida pelo ASP.NET com CSP `'self'` (texto do visitante sempre via `textContent`; a única exceção é `img-src
https://laddertournament.com.br`, para o logo do torneio no Pick and Ban). `AssetVersions` põe a versão
de cada script na página para o navegador nunca usar uma cópia velha.

- **Página inicial** (`#/`, `introPage` no `app.js`, pedido do usuário em 04/12/2026): apresentação do alarme (título,
  texto, "Browse build orders" → `#/builds`, "▶ Test the voice" toca o exemplo e abre o painel de voz do cabeçalho), o
  logo grande (`logo-large.webp`, centrado no corpo redondo do cronômetro para ficar concêntrico com o mostrador; só escala, nunca esticado) num mostrador de cronômetro feito em CSS e três passos de "How it works". **A lista
  de builds é `#/builds`** (o link "Builds" do cabeçalho e os "Back to the builds"); o logo do cabeçalho leva a `#/`.
  Um caminho desconhecido continua abrindo a lista.
- **Draft do torneio**, no menu **"Pick and Ban System"** desde 13/12/2026 (`#/tournament`, `tournamentPage` no `app.js`, pedido do usuário em 04/12/2026): picks e bans de
  uma partida do Ladder Tournament (laddertournament.com.br, regras 7 e 8). **O código não fica neste repositório
  público**: a página (`Private/tournament.js`, no `.gitignore`) e a API dela (um módulo de servidor, ver "Módulos
  privados" abaixo) moram no repositório privado de deploy, que os copia para `Private/` no publish; o README de lá
  documenta o draft (desafio entre duas contas, cada time na sua vez ou o desafiante escolhendo tudo, imagens dos
  mapas). Aqui ficam só o gancho: `Site:TournamentUsers` (appsettings, nomes de usuário, sem diferenciar maiúsculas;
  vazio = ninguém; pedido do usuário, 05/12/2026: "deixe visível somente para meu usuário") → `TournamentAccess`, que
  um módulo pode ampliar com `AlsoAllow` (a conta convidada para um draft vê a página) — `IsListed` continua sendo só a
  lista. O `/api/account/me` diz `tournament: true/false`. **Sem login** (pedido do usuário, 16/12/2026: "o menu Pick and
  Ban System precisa estar visivel tambem para quem nao estiver logado, somente para criar etc ai precisa autenticar"):
  o link do menu (`#nav-tournament`) aparece para o visitante, `#/tournament` mostra uma apresentação com "Log in" e
  "Sign up", e o link de um draft (`#/tournament/<id>`) vai para o login e volta ao draft (`?next=`). O `renderNav` só
  esconde o link de uma conta logada que o servidor não permite. A página do draft sai só em `GET /api/private/tournament` para conta permitida (404 para os outros,
  `private, no-store`, endereço sem `.js` para nenhum cache de borda guardar). Para rodar localmente, copie de lá
  `private/tournament.js` para `src/Coh3Builds.Site/Private/` e o `Coh3Builds.Tournament.dll` compilado para
  `src/Coh3Builds.Site/Private/extensions/` (ou para o `Private/extensions` da pasta publicada). Sem eles, a rota dá
  404 até para conta permitida. O draft antigo, só no navegador, esteve no histórico público até 05/12/2026. Os textos
  do i18n e o CSS daquela versão continuam públicos; a página nova traz os próprios.
- **Módulos privados** (`SiteExtensions`, `ISiteExtension`, 05/12/2026): no fim do `Program.cs` o site carrega cada
  `.dll` de `Private/extensions` (relativo ao content root; nenhum por padrão, a pasta não existe aqui) e chama
  `Map(SiteExtensionHost)`, que dá o `WebApplication` (para mapear rotas), o `IDocumentStore`, a conta logada (`Me`),
  `FindAccount`/`GetAccount`, `ListAccountNames` (usuário e nickname de todas as contas, os dois já públicos, nunca o e-mail; para a lista de adversários do Pick and Ban) e o `TournamentAccess`. Dll inválida ou que falha é logada e pulada, nunca derruba o
  site. **`IDocumentStore`** (`DocumentStore.cs`): documentos JSON genéricos por coleção (`^[a-z0-9_-]{1,40}$`), com
  id, lista de contas membros (até 16; `ListFor` traz os de uma conta, mais novo primeiro; `ListAll` traz a coleção inteira, até 500, para a página de admin de um módulo) e versão para concorrência
  otimista (`Save` com a versão esperada, 0 = criar; devolve null se outro gravou antes). SQLite (tabelas `documents`
  e `document_members`, no mesmo banco das builds) e Firestore (coleção `ext_<coleção>`, versão checada em transação).
  Testes no `DocumentStoreContract` (SQLite sempre; Firestore com emulador).

- **Catálogo** (`SiteCatalog`, `GET /api/catalog`): unidades (custo, `buildSeconds`, upgrades de esquadrão), bases,
  upgrades e battlegroups por facção, do resolver do `coh3-data`; cada battlegroup leva a lista de unidades via
  `BattlegroupCatalog.UnitsWith`. Mais os `signals` das escolhas (`Builds.BuildChoices.Signals`).
- **Builds** (`BuildStore`, SQLite; `FirestoreBuildStore` no ar): passos
  `{at: segundos, kind: unit|building|upgrade|choice|note, name, quantity, squad?, options?}`, `at` = quando pedir a
  1ª unidade. **Publicar exige conta**: o build guarda `owner_id`/`owner_username` e só essa conta edita ou apaga; o
  autor mostrado é o nickname da conta. **Builds de antes das contas** (feitos sem login) continuam públicos e seguem
  com o edit token antigo (só o SHA-256 no banco, o navegador guarda no `localStorage`): só o navegador que publicou
  edita; ao entrar numa conta, esse navegador manda os tokens (`POST /api/account/claim`) e os builds passam para a
  conta. Em qualquer outro lugar, "Customize" faz uma cópia. Um link antigo `#/edit/<id>?token=...` só tira o token
  da barra de endereço. 3 denúncias escondem o build (base nunca). Edição/exclusão/denúncia: 30 escritas/10 min por
  rede. `BuildValidator` só aceita nome que existe na facção (e no battlegroup, se escolhido), sinais do vocabulário
  fixo, até 60 passos, 0:00–60:00. **Armadilha**: título > 80 caracteres faz o validador pular um build de base (só
  aparece no log).
- **Contas** (`Accounts.cs`). **Login próprio** (usuário + senha, não Steam): usuário 3–24 `[A-Za-z0-9_.-]` começando
  por letra/dígito, único sem diferenciar maiúsculas; senha 8–128, guardada só como hash do ASP.NET Core Identity
  (`PasswordHasher`, PBKDF2-HMAC-SHA512 com sal); login com usuário inexistente também confere uma senha (mesmo tempo
  de resposta). **Perfil**: nickname do CoH3 (1–32, mostrado nos builds; trocar renomeia o autor dos builds da conta)
  e o profile id da Relic opcional (o número do link do coh3stats; a página aceita colar o link inteiro, que também
  preenche o nickname) → link `coh3stats.com/players/<id>/<nickname>`. **Nada confere que a conta do jogo é da
  pessoa** (dito no cadastro). **Sessão**: cookie `coh3_session` HttpOnly, SameSite=Lax, Secure no https, 30 dias;
  token aleatório e só o SHA-256 no banco (`sessions`); a API só aceita JSON, então outro site não passa do preflight
  de CORS. **Rotas**: `#/login`, `#/signup` (`?next=` volta para onde estava; "New build"/"Customize"/"Save" sem
  login levam para lá, o rascunho espera), `#/me` (meus builds, salvos, editar perfil, trocar senha, sair),
  `#/u/<usuário>` (perfil público). **Salvos**: "☆ Save" guarda no perfil (`saved`). **API**:
  `GET /api/account/me`, `POST /api/account/register|login|logout|claim`, `PUT /api/account/me|password`,
  `GET /api/account/builds`, `GET|PUT|DELETE /api/builds/{id}/save`, `GET /api/users/{usuário}`, e os do e-mail e da senha (abaixo). Limites: login/troca
  de senha 10/10 min por rede (`auth`), cadastro 5 por dia por rede (`register`). **Armazenamento**: SQLite
  (`accounts`, `sessions`, `saved`, colunas em `builds`) e Firestore (`accounts/{id}` +
  `accounts/{id}/saved/{buildId}`, `usernames/{usuário minúsculo}` → id, criado em transação junto com a conta para o
  nome ser único, `sessions/{hash}`). Testes no `BuildStoreContract` (SQLite sempre; Firestore com emulador).
- **E-mail da conta** (`Email.cs`). **Obrigatório no cadastro, opcional para contas antigas** (feitas antes do e-mail:
  `#/me` mostra "Add an email so you can recover your password."). Guardado aparado e em minúsculas, até 254 caracteres,
  checagem sã (`AccountValidator.NormalizeEmail`: ASCII, sem espaço/aspas/barra — o e-mail é id de documento no
  Firestore —, domínio com ponto); **uma conta por e-mail**: SQLite com índice `UNIQUE` (`accounts_email`, colunas
  `email`/`email_verified` acrescentadas com `AddColumn`, que agora aceita a tabela) e Firestore com `emails/{e-mail}` →
  id, criado/trocado em transação junto com a conta (como `usernames/`). **Privado**: só `GET /api/account/me` devolve
  `email`/`emailVerified`; nunca em `/api/users/{usuário}`, numa página pública nem no log. **Confirmação**: no cadastro e
  ao trocar o e-mail, um token (`AccountTokens`: aleatório, só o SHA-256 guardado, 48 h, uso único) vai por e-mail como
  `<Site:PublicUrl>/#/verify?token=…`; a página `#/verify` tira o token da barra de endereço e manda `POST
  /api/account/verify {token}` (sem login: o link pode abrir em outro aparelho). O token guarda o hash do e-mail para o
  qual foi mandado: trocar o e-mail depois torna o link inútil. Usar um token apaga os outros do mesmo tipo da conta;
  tokens vencidos da conta saem quando ela ganha um novo (tabela `tokens` / coleção `tokens/{hash}`, com `kind`,
  `accountId`, `subject`, `expiresAt`). **Trocar/adicionar o e-mail** (`PUT /api/account/email {email, password}`) **pede
  a senha atual** (o e-mail recupera a senha: uma sessão emprestada não pode apontá-lo para outro lugar); libera o antigo
  e deixa o novo não confirmado. "Resend email" = `POST /api/account/resend-verification`. Os dois mandam no máximo 3
  e-mails por hora por rede **e** por conta (`MailLimiter`, em memória; a troca gasta a vez antes de checar se o e-mail
  está em uso, então isso também limita descobrir e-mails). **Decisão**: no cadastro, um e-mail já usado responde "This
  email is already used by another account" (como o usuário já em uso), limitado pelos 5 cadastros por dia por rede.
  **Envio**: `IEmailSender`; `ResendEmailSender` (`POST https://api.resend.com/emails`, `Authorization: Bearer
  <Email:ResendApiKey>`, `from` = `Email:From`, padrão `coh3builds <no-reply@coh3builds.com>`, `HttpClient` do
  `IHttpClientFactory`, 10 s) quando há chave. **Templates do Resend** (`Email:Templates`, padrão `true`): cada e-mail vai
  como o template publicado de alias `confirm-email`/`reset-password`/`password-changed` (variáveis `CONFIRM_URL`/`RESET_URL`/
  `FORGOT_URL`; `from` e `subject` mandados mesmo assim); se o Resend recusar com 4xx (não 429), vai de novo com o texto/HTML
  do código, uma vez. Mudar o texto de um e-mail = editar o template no painel **e** o `AccountEmails` (o reserva); sem ela, `LogEmailSender` só loga "Email (<tipo>) not sent: no email
  provider configured" e, **só** em Development ou com o servidor ouvindo apenas em loopback (`IServerAddressesFeature`),
  também o link. Falha no envio vai para o log só com o tipo e o status/exceção (nunca o endereço, o link ou a chave) e
  o visitante vê só uma mensagem genérica. Os e-mails (texto + HTML simples) **não levam nada que o dono da conta
  escreveu** (nickname, usuário), para ninguém usar o site para mandar texto seu ao endereço de outra pessoa. **Links
  sempre de `Site:PublicUrl`** (padrão `https://coh3builds.com` no `appsettings.json`), nunca do Host da requisição.
  **Testar local**: `Site__PublicUrl=http://127.0.0.1:5180` (e de preferência `Site__DatabasePath` num banco
  temporário) e copiar o link do log.
- **Esqueci a senha** (por e-mail). Login → "Forgot password?" → `#/forgot` (um campo, Email) → `POST
  /api/account/forgot {email}`: **sempre a mesma resposta** ("If that email belongs to an account with a confirmed
  email, we sent a link.") **e o mesmo tempo** (1,5 s): o trabalho (achar a conta, criar o token, mandar) corre ao lado
  de um atraso fixo e a resposta não espera o provedor de e-mail; o trabalho continua dentro da requisição, onde a CPU
  não é estrangulada (no ar a CPU só anda durante requisições). Manda **só para e-mail confirmado**; token `reset`, 1 h,
  uso único, preso ao hash do e-mail (trocar o e-mail invalida o link). Limites: 3 por hora por rede (429, que não
  revela nada) e 3 por hora por conta (passou disso, nada é mandado, mesma resposta). O link
  `<Site:PublicUrl>/#/reset?token=…` abre a página com a senha nova duas vezes → `POST /api/account/reset {token,
  password}`: as regras de senha de sempre são checadas **antes** de gastar o link (`IBuildStore.FindToken` lê sem
  usar; depois `ConsumeToken`, atômico — no Firestore em transação); grava o hash novo, **apaga todas as sessões da conta**
  (`DeleteSessions`) e manda entrar de novo (`#/login`). Depois de um reset ou de uma troca de senha no perfil vai um
  aviso curto "Your coh3builds password was changed" ao e-mail da conta, **só se confirmado** (um e-mail não confirmado
  pode ser de outra pessoa, por erro de digitação). Conta sem e-mail confirmado não recupera a senha por e-mail: a página
  aponta para o formulário de contato.
- **Importar build de um replay**. Página `#/import` (só com login): o jogador escolhe um `.rec` e a página manda o
  arquivo cru (`POST /api/import/replay`, `application/octet-stream`, até 20 MB: o limite de 256 KB das outras
  requisições é trocado só aqui). O servidor grava num arquivo temporário, roda o `replay-cli` e o
  `ReplayBuildOrder.ReadAsync` (unidades/upgrades cancelados na fila e construções canceladas já saem), **apaga o
  arquivo** e devolve, por jogador humano: time (1/2), facção, battlegroup, os passos para o editor e a **linha do
  tempo completa** (unit, building, upgrade, battlegroup, unlock, ability). Nada fica guardado; os nomes do replay
  voltam só para quem enviou. **Conversão** (`ReplayImport.ToPlayer`): unidade do catálogo → passo `unit`; a mesma
  unidade pedida em seguida (dentro do tempo de build × quantidade + 15 s, `QueueSlackSeconds`) soma na quantidade,
  depois disso vira passo novo; base e upgrade global do catálogo, a 1ª vez de cada; desbloqueio de battlegroup →
  texto "Unlock X"; call-in que não é unidade do catálogo → texto "Call in X"; até 60 passos (`truncated`).
  Battlegroup pelo nome ou, quando o jogo só tem o nome técnico (`polish_cavalry_uk`), pelo id do catálogo com que ele
  começa (`polish_cavalry`). "Use this build" grava o rascunho e abre o editor. Limites: 10 importações por hora por
  rede (`imports`), uma leitura por vez (`SemaphoreSlim`), 60 s por replay (o `SubprocessReplayParser` mata o
  `replay-cli` se cancelado). **No ar**: a imagem compila o `replay-cli` num estágio `rust:1-bookworm` (mesmo Debian do
  `aspnet:9.0`, mesma glibc); `Site:ReplayCli=/app/replay-cli`. Os nomes dos pbgids vêm de `pbgids.json` (~0,5 MB),
  que o `--export-catalog` grava ao lado do `catalog.json` (`MapBlueprintNameResolver`), o deploy (privado) envia ao
  bucket e o CI baixa; sem ele, a importação responde 503. **Depois de um patch do jogo**, o `-AssetsOnly` atualiza
  também esse arquivo.
- **Contra enxurrada de builds**. **Rede** = `Networks.Of`: o IP, ou o /64 inteiro no IPv6; vale para todos os
  limites e para o limite de likes. Camadas: (1) corpo da requisição até 256 KB (Kestrel) → 413; (2) `GlobalLimiter`:
  no máximo 2 escritas **simultâneas** por rede em `/api` (GET nunca) → 429; (3) política `creates`: 5 builds novos
  por hora por rede (em memória: zera num deploy/reinício); (4) `CreateGuard`, contado nos builds guardados: 20 builds
  novos por rede em 24 h → 429, 300 novos no site todo em 24 h → 503, e 5000 builds de visitante no total → 503
  (editar continua); `Site:Limits:PerNetworkPerDay/PerDay/MaxBuilds` troca os números. Base nunca conta. Checar e
  gravar passam por um `SemaphoreSlim` (o site roda com 1 instância). Cada build novo guarda `creator_network`
  (SQLite) / `creatorNetwork` (Firestore) = HMAC da rede com a chave dos likes (nunca o IP). O 429 do rate limiter
  volta em JSON (`errors`), então o editor mostra a mensagem, e o rascunho continua salvo.
- **Texto e escolhas no editor**: aba "Text & choices" da paleta. **Passo de texto** = `kind: "note"`, o texto em
  `name` (1–140 caracteres, `BuildValidator.MaxNoteLength`, sem caracteres de controle), lido em voz alta como
  escrito. **Escolha** = `kind: "choice"` com até 6 opções, cada uma com facção do adversário (ou qualquer), um sinal
  do vocabulário fixo e o que fazer: unidade, base, upgrade (global ou de esquadrão já no build) ou texto. Algo que a
  facção/battlegroup não tem aparece como "⚠ ... (not available)", nunca trocado em silêncio. **Regra do
  "otherwise"** (`resolveChoices`): o "otherwise" genérico só sai quando a facção do adversário tem o próprio
  "otherwise".
- **Rascunho salvo no navegador**: o editor guarda o rascunho em `localStorage['coh3-build-drafts']` (chave `new`,
  `copy:<id>` ou `edit:<id>`; até 10, 30 dias) 300 ms depois de qualquer mudança e na saída da página
  (`pagehide`/`beforeunload`, que também pergunta "sair do site?" se há mudança). Ao abrir o editor de novo: "Your
  unsaved changes from ... are back" com "Discard them". Publicar/Salvar ou Cancelar apaga o rascunho. **Armadilha**:
  o clique em Publish/Cancel também chega ao listener do editor e agendava um salvamento depois do `forget()`; por
  isso o `forgotten`.
- **Loop do late game**: campo opcional `loop: {from, every}` em segundos (`BuildLoop`). Os passos com `at >= from`
  tocam uma vez e depois de novo a cada `every`, até 60:00 ou Stop. `BuildValidator.CheckLoop`: `every` de 0:30 a
  15:00, pelo menos um passo depois de `from`, e os passos repetidos cabem numa rodada. No navegador, `expandLoop`
  copia os passos antes do `onePerUnit`. SQLite: coluna `loop` (JSON; banco antigo ganha a coluna com `ALTER TABLE`).
  Nos `alarm-builds/*.json`: `"loop": {"from": "20:00", "every": "3:00"}`. **Liga/desliga** (pedido do dono, 12/12/2026):
  num build com loop, o painel do alarme tem "↻ Repeat the loop", **marcado por padrão** e lembrado no navegador
  (`prefs.loop`, como `follow`/`float`). Desmarcado, o `expandLoop` recebe `null` (os passos ↻ tocam uma vez), as marcas
  ↻ ficam apagadas e a nota abaixo dos passos diz que o loop está desligado. Com o alarme tocando, trocar não zera o
  relógio: `BuildAlarm.setSteps` põe os passos novos e conta como feitos/avisados os que já passaram.
- **Likes**: sem login, um like por visitante. O navegador guarda um id aleatório (`coh3-visitor`) e manda em
  `X-Visitor`. Guarda só HMAC-SHA256 do id e do IP (chave `Site:LikeKey`, base64 ≥ 32 bytes, obrigatória no ar e
  guardada no Secret Manager; sem ela, local, é criada uma vez no banco), e cada rede conta no máximo
  `MaxLikesPerNetwork` = 3 por build (429 depois disso). Rate limit de 60 likes/10 min por IP. A lista ordena por likes
  (empate: base, depois mais novo; `?sort=new` = mais novos) e os 3 mais curtidos com ≥ 1 like ganham "★ Top".
- **Comentários nos builds** (`Comments.cs`, pedido do usuário em 23/12/2026: "nas builds, em baixo consegue deixar uma
  caixa de comentario"): seção "Comments" no fim da página do build (`commentsSection` no `app.js`), mais nova primeiro, 50
  por vez ("Show older comments", `?before=<id>`). **Só com conta** (visitante lê e vê "Log in to comment"). Texto puro
  (`CommentRules.Check`: 1–1000 caracteres, até 30 linhas, quebras de linha guardadas como `\n`, no máximo uma linha em
  branco seguida, sem caracteres de controle nem os que mudam a direção do texto, U+202A–202E e U+2066–2069; só caracteres
  invisíveis = vazio), mostrado com `textContent` e `white-space: pre-wrap`. **Teto por build**: `MaxPerBuild` = 500
  comentários, contando os escondidos (409 "This build has too many comments already." depois disso), porque a lista é
  pública e lê todos os comentários do build. O autor edita
  (`editedAt`, "edited") e apaga o seu; o **dono do build** apaga qualquer um do build dele; **moderadores** apagam qualquer
  um, veem os escondidos e restauram. Apagar é **de vez** (decisão do usuário). **Denúncia**: só logado, uma por conta
  (só o HMAC da conta, chave dos likes), ninguém denuncia o próprio; `HideAtReports` = 3 denúncias **ainda não vistas**
  escondem (`reports - cleared >= 3`); "Restore" põe `cleared = reports`, então só denúncias novas de outras contas
  escondem de novo. **Moderadores** (`CommentModerators`): `Site:CommentModerators`, ou, sem ela, `Site:TournamentUsers`
  (os admins do Pick and Ban, pedido do usuário: "os mesmos"); o poder é **só sobre comentários**; `/api/account/me`
  diz `commentModerator`. **API**: `GET|POST /api/builds/{id}/comments`, `PUT|DELETE /api/comments/{id}`,
  `POST /api/comments/{id}/report|restore`; limites: política `comments` (10 novos por hora por rede) e `writes` para
  editar/apagar/denunciar/restaurar. O log diz só "Comment removed by a moderator." (nunca quem, de quem ou o texto). Trocar
  o nickname renomeia os comentários; apagar o build apaga os comentários. **Contagem** "💬 N" nos cartões (`Build.Comments`,
  só os visíveis): SQLite conta na leitura (`comment_count` no `LikesColumn`; tabelas `comments` e `comment_reports`);
  Firestore guarda o campo `comments` no build, mudado na mesma transação quando um comentário aparece ou some para todos
  (coleção `comments/{id}` com `buildId`, `reporters` = hashes; lido inteiro por build e ordenado no código, sem índice
  composto). Testes no `BuildStoreContract` e em `CommentRulesTests`.
- **Autoria e contato**: rodapé "Made by frodoeric" com link para o perfil do GitHub e "Contact"; "Partner:
  laddertournament.com.br" (parceiro, pedido do usuário); mais "Unit portraits
  © Relic Entertainment / SEGA". Página `#/contact`: assunto de lista fixa (`suggestion`/`problem`/`other`), mensagem de
  10 a 2000 caracteres e contato opcional (até 120). `POST /api/contact` valida com `ContactValidator`, grava com
  `IBuildStore.SaveContact` (SQLite: tabela `contact`; Firestore: coleção `contact`) e loga só o assunto. **Não manda
  e-mail**: o dono lê no console do Firestore (coleção `contact`) ou com `ListContacts()`. Contra spam: 5 mensagens
  por hora por IP e um campo escondido (`website`) que bots preenchem (mesma resposta, nada guardado).
- **Builds de base** = `alarm-builds/*.json` (`BaseBuilds`, `seed_key` = nome do arquivo, atualizados quando o arquivo
  muda, validados como os do visitante; o que não passa vai para o log). Formato:
  `{title, myFaction, mode?, patch?, source?, map?, vsFaction?, battlegroup?, loop?, steps:[{at:"m:ss", unitName, unitNamePt?, quantity, kind, squad, options}]}`.
  Sem nome de jogador nos arquivos (só "jogador do top"); desbloqueios de battlegroup entram como passos `note`.
  `top-build-*-1v1.json` não têm `battlegroup` (aparecem com qualquer filtro). **Não existe fonte pública de builds**
  (coh3stats/cohstats não têm dataset de build order; o cohdb mostra o build de cada replay, sem API nem licença):
  builds novos são escritos à mão.
  **Builds de time** (`top-build-<facção>-3v3.json` / `-4v4.json`, pedido do usuário em 09/12/2026: "crie builds para
  3x3 e 4x4"): uma estratégia por facção e modo, a de melhor recorde naquele modo nas páginas de build order do cohdb
  (patch 3.0.5); tempos = medianas das vitórias públicas com aquele build em partidas 3v3/4v4 de ELO médio 1200+ (a
  página `/replays/<id>/builds` do cohdb tem cada passo com o tempo). Poucas 3v3 na amostra: os tempos dos builds 3v3 vêm
  quase todos de 4v4 (abertura igual), e cada `notes` diz quantos jogos. Os 4v4 têm o battlegroup mais comum entre os
  vencedores; os 3v3 não têm. No cohdb, páginas com `?` (filtro de modo, variantes) caem numa checagem anti-robô; as
  páginas sem query respondem.
- **Tags em vez de títulos lotados**: o título diz só a estratégia ("Barracks Motor Pool", "Heavy Armor"); modo, facção,
  battlegroup ("any battlegroup" sem ele) e adversário ("vs any" sem ele) aparecem como chips (`buildTags` no `app.js`).
  Campo opcional `mode` ("1v1", "2v2", "3v3", "4v4"; null = qualquer modo, `BuildValidator.Modes`), em `BuildInput`/`Build`,
  na coluna `mode` (SQLite, via `AddColumn`) e no campo `mode` (Firestore; documento sem ele = qualquer modo). A lista tem o
  filtro **Mode** primeiro (`GET /api/builds?mode=`; build sem modo aparece em todos os filtros). Builds de base têm
  `"mode"` no JSON; "Use this build" de um replay põe o modo do replay quando é 1v1..4v4 (um "2v1" fica sem modo).
- **Patch do jogo por build**: campo opcional `patch` ("3.0.4"; `^\d+\.\d+(\.\d+)?$`, até 12 caracteres,
  `BuildValidator.ValidPatch`), coluna `patch` (SQLite) e campo `patch` (Firestore). O patch atual vem de
  `Site:CurrentPatch` (`appsettings.json`) e a página o lê uma vez em `GET /api/site` → `{ "currentPatch": "3.0.4" }`.
  **Aviso de desatualizado** compara com `Site:BalancePatch` (o último patch que mudou balanceamento, hoje 3.0.3), não com o atual: o 3.0.4 foi hotfix sem balanceamento e marcava todos os builds oficiais. Atualize os dois a cada patch (`BalancePatch` só quando houver mudança de balanceamento).
  Chip com o patch; mais velho que o atual (comparado número a número, `comparePatch`) vira "3.0.2 · possibly outdated"
  com tooltip. Editor: campo de texto, padrão = patch atual num build novo (cópia e edição mantêm o do build). Importado de
  replay = patch atual. Builds de base: `"patch"` no JSON, tirado das notas (o mais novo citado). **A cada patch do jogo,
  troque `Site:CurrentPatch`** (no ar, a configuração do deploy, que fica no repositório privado, pode sobrescrever).
- **Sinais que dizem algo**. (a) **Origem**: campo opcional `source` (até 80 caracteres, sem caracteres de controle),
  coluna/campo `source`; o cartão mostra a origem no lugar de "by community" e, num build de conta, também "by
  <nickname>" com link para o perfil (o cartão virou `div` com o link do título cobrindo tudo, `.card-link::after`, para o
  link do autor funcionar dentro dele). Editor: "My own build" (sem `source`, aparece "by <nickname>"), "Imported from a
  replay", "From a player…" (grava "From <texto>") e "Other…" (texto livre). "Use this build" de um replay põe "Imported
  from a replay". Builds de base têm `"source"` no JSON. (b) O selo "base" virou **Official**, com tooltip. (c) **Usos**:
  o primeiro Start de cada carregamento da página do build chama `POST /api/builds/{id}/use` com o `X-Visitor`; conta no
  máximo uma vez por visitante, build e dia UTC (política `uses`: 30/10 min por rede). Guarda só o HMAC (chave dos likes)
  de visitante + build + dia: SQLite na tabela `uses_seen` (dias passados são apagados a cada novo uso) + coluna `uses`
  (`INTEGER NOT NULL DEFAULT 0`, `AddColumn` ganhou o tipo); Firestore em `builds/{id}/uses/{hash}` com `expiresAt` (dá
  para ligar uma política de TTL do Firestore nesse campo, grupo de coleções `uses`) + `FieldValue.Increment` no campo
  `uses`, na mesma transação. Apagar o build apaga os usos. "▶ used N×" nos cartões e na página (some com 0); a lista
  ganhou a ordem "Most used" (`?sort=used`: usos, depois likes). (d) **Visualizações** (pedido do dono): abrir a página
  do build chama `POST /api/builds/{id}/view` uma vez por carregamento; conta igual aos usos (uma vez por visitante, build
  e dia UTC; política `views`: 120/10 min por rede), pelo mesmo código (`CountOnce`): mesma tabela `uses_seen` / mesma
  subcoleção `uses`, com a chave do hash começando por `view:` em vez de `use:` (`SeenKey`), e coluna/campo `views`.
  "👁 N views" nos cartões e na página (some com 0; a página mostra já contando a visita).
- **Estatísticas por dia** (`Stats.cs`, pedido do dono em 25/12/2026: "estatísticas por dia com uma página só para mim",
  depois "deixa para acesso para os admins"): cada Start e cada visualização que **conta** (`CountOnce`) também soma 1 no
  dia UTC daquele build, na mesma transação: SQLite na tabela `daily_counts` (`day`, `build_id`, `uses`, `views`);
  Firestore em `stats/{dia}` = `{ uses: { <buildId>: n }, views: { <buildId>: n } }` (`Set` com `MergeAll` +
  `FieldValue.Increment`). Só contagens, nada de visitante. Apagar um build **não** apaga os dias dele (o total do dia
  continua verdadeiro; a página mostra "(deleted build)"). `IBuildStore.DailyCounts(de, até)` lê; `SiteStats.Report` monta
  os últimos N dias (1–365, todo dia listado, zeros incluídos) e os builds por starts, depois views. `GET
  /api/private/stats?days=` só para os admins (`TournamentAccess.IsListed`, a lista `Site:TournamentUsers`; 404 para os
  outros, `private, no-store`); o `/api/account/me` diz `stats: true/false`. Página `#/stats` (`statsPage` no `app.js`,
  link "Statistics" no cabeçalho só para admin): períodos de 7/30/90/365 dias, um gráfico de barras por medida (um eixo
  cada, altura via `el.style`, que a CSP deixa) e tabelas por build e por dia. **Os dias de antes do deploy disso aparecem
  zerados**: antes o site só guardava o total por build.
- **Builds incompletos e escolhas mais claras**: o passo de escolha ("se vir X, faça Y") tem ícone próprio, um "if"
  em cinza escuro (`--fork`; o garfo "⑂" saía minúsculo nas fontes do sistema), com tooltip "Choice: depends on what the opponent does" — antes era um "?" laranja que
  parecia unidade não reconhecida. Um passo cuja unidade/base/upgrade (ou opção de escolha) não existe no catálogo atual
  para a facção (e para o battlegroup, se tiver) conta como **não identificado** (`isKnown`/`unknownSteps` no `app.js`,
  calculado no navegador a partir do `/api/catalog`, mesma regra do `BuildValidator`, sem diferenciar maiúsculas): o
  cartão mostra "⚠ 2 steps without an identified unit" e contorna o ícone; a página do build mostra o mesmo aviso acima
  dos passos e marca as linhas (⚠). Acontece com builds salvos antes de um patch renomear uma unidade. O editor continua
  marcando os passos inválidos como antes.
- **Filtros da lista** (pedido do dono: o modo é o mais importante). Barra em duas linhas: em cima o **Mode** (chips
  maiores), a **busca** e, logado, **All builds / My builds / Saved** (de `/api/account/builds`, lido uma vez); embaixo
  facção, battlegroup, adversário, **Patch** (os patches dos builds carregados, o mais novo primeiro, "(current)" no atual)
  e **Map** (os mapas dos builds carregados; o campo só aparece quando algum build tem mapa), e a ordem. Modo, facção,
  battlegroup e adversário vão ao servidor como antes; patch, mapa e busca são filtrados no navegador sobre a lista
  carregada (até 200; `matchesFilters`), e as listas da conta são filtradas e ordenadas (`sortBuilds`) no navegador. Build
  sem modo, adversário, patch ou mapa aparece em qualquer filtro desses. A busca (sem diferenciar maiúsculas, todas as
  palavras) olha título, autor, origem, notas, battlegroup, mapa e os nomes de unidade/base/upgrade dos passos e opções.
  Tudo fica nas prefs (`patch`, `map`, `q`, `scope`). **Mapa**: campo opcional `map` (nome do cenário do jogo,
  `^[a-z0-9_]+$`, até 60, `BuildValidator.ValidMap`), coluna/campo `map`; chip com nome legível (`mapName`:
  "ancona_railyard_2p" → "Ancona Railyard"); no editor, texto livre com `datalist` dos mapas que os builds já usam; "Use
  this build" de um replay põe o mapa do replay. Nenhum build de base é de um mapa só (nenhum cita Ancona Railyard ou
  outro mapa), então nenhum tem `"map"`.
- **Teste de voz no cabeçalho**: botão "🔊 Test voice" no topo de todas as páginas (`index.html`; no celular só o 🔊) abre
  um painel com Voice language (os 8 idiomas do site), Voice (a mesma lista e preferência por idioma do alarme), **Volume** (0–100%,
  `prefs.volume`, padrão 100) e "▶ Play", que dá os dois bipes e fala a frase de exemplo (`sampleLine` no `alarm.js`). O
  alarme usa o mesmo volume na fala (`SpeechSynthesisUtterance.volume`) e nos bipes (ganho do WebAudio; 0 = sem bipe). O
  "Test voice" da página do build usa o mesmo código (`playSample`/`BuildAlarm.sample`); mudar idioma, voz ou volume no
  painel com o alarme tocando vale na hora, sem reiniciar (`onVoicePrefs`). Um só `AudioContext` por página
  (`audioContext()`). Fecha com ×, Esc ou clique fora.
- **Visual e tema**: visual "manual de campo" (`styles.css`): barra do topo verde-oliva escura com linha âmbar, âmbar como
  a única cor de ação (`--accent` = texto/link, `--accent-fill` = fundo de botão), rótulos em fonte condensada do sistema
  (Bahnschrift/DIN Alternate; a CSP `'self'` não deixa usar fonte da web), tempos em monoespaçada. O topo e o painel do
  alarme (`.top, .player`) são escuros nos dois temas, com variáveis próprias. As cores de categoria (`--infantry`...) não
  mudam: a faixa de ícones é lida pela cor. As setas dos `select` são um SVG `data:` (`--select-arrow`, uma por tema).
  **Tema**: botão de ícone no cabeçalho (`#ui-theme`): sol = tema claro em uso, lua = escuro; um clique troca para o outro
  e o ícone acompanha. `localStorage['coh3-build-theme']` = `light`/`dark`; sem chave (antes do 1º clique) segue o
  `prefers-color-scheme`, e o ícone também. `theme.js` é um script clássico no `<head>` que põe `data-theme` no `<html>`
  antes de desenhar (sem piscar o outro tema) e entra na cadeia do `AssetVersions`. As cores escuras estão em dois blocos
  iguais (`:root[data-theme="dark"]` e a media query com `:root:not([data-theme="light"])`): **mude os dois juntos**.
- **Idiomas do site** (`i18n.js`): English, Português, Español, Deutsch, Русский, 日本語, 한국어, 中文. O texto em inglês fica no código e
  **é a chave**: `t('Best: {name}', { name })`, `tn(n, 'um', 'outros')` (`{n}` é o número); cada outro idioma é
  `wwwroot/i18n/<código>.json` (`{"texto em inglês": "tradução"}`), carregado antes de desenhar a página (`await
  initLanguage()` no topo do `app.js`). Texto que falta no arquivo sai em inglês. **Idioma**: o escolhido no seletor do
  **rodapé** (`localStorage['coh3-build-ui-language']`, recarrega a página), senão **inglês** (decisão do dono: nunca o
  idioma do navegador); `<html lang>` acompanha. O texto fixo do `index.html` usa `data-i18n` (texto) e `data-i18n-title`. As mensagens
  **fixas** do servidor (erros sem valor dentro) também estão nos arquivos e o `api()` traduz quando batem exatamente; as
  com valor ("Step at 1:30: ...") e os e-mails ficam em inglês. **Não traduzir** nomes do jogo (unidades, bases,
  upgrades, battlegroups, DAK, Wehrmacht). O que fica **gravado** no build continua em inglês (`source` "Imported from a
  replay"/"From X" é traduzido só na tela, `sourceLabel`). **Versão**: `i18n.js` entra na cadeia do `AssetVersions`
  (`from './i18n.js'`), o hash inclui os `i18n/*.json`, e o `i18n.js` pede o JSON com o mesmo `?v=`. **Texto novo na
  página**: escrever em inglês com `t()` e pôr a tradução nos 7 arquivos (texto sem tradução aparece em inglês).
- **Alarme no navegador** (`alarm.js`, porta do alarme desktop original): `speechSynthesis` e bipes por WebAudio. Cada
  unidade de um passo é pedida um tempo de build depois da anterior (30 s se desconhecido). **Voz**: `voicesFor` põe
  primeiro as neurais ("Natural"/"Online", Edge), depois as do Google (Chrome), por último as do Windows. Seletor
  "Voice" lembrado por idioma (`prefs.voices`). **Idioma padrão da voz = o do site** (`voiceOf`), enquanto o visitante
  não escolher outro; as preferências (`coh3-build-prefs`) guardam **só o que o visitante escolheu** (versão `v: 2` apaga
  uma vez o idioma salvo antes disso). **Frases por idioma** (`PHRASES` no `alarm.js`: en, pt, es, de, ru, ja, ko, zh;
  `phrasesFor("de-DE")`): "Em 10 segundos", "construir X", "pesquisar X", "desbloquear X", quantidade, facções e as
  condições das escolhas (en/pt vêm do servidor, `BuildChoices.Signals`; as outras ficam no `alarm.js`). Russo com as 3
  formas do plural ("секунду/секунды/секунд"). Nomes de unidade ficam em inglês (são os do jogo). Uma por opção de
  escolha, nomes falados curtos (`spokenUnit`); passo/opção `note` é lido como escrito, e aceita `namePt` (dito pela voz
  pt). **Idioma sem voz no navegador** (comum com coreano/japonês no Windows): a página avisa abaixo do seletor. Relógio = `performance.now()` a cada tick, ticks de um Web Worker; mede e mostra o atraso de cada
  aviso. Sem início automático: o jogador aperta Start. **Clicar num passo com o alarme tocando** (ou Enter nele) leva o
  relógio até ele, para frente ou para trás (`BuildAlarm.jumpTo`): os passos dali em diante voltam a ser ditos (o clicado
  na hora, "Agora: ...") e os de antes contam como feitos; num passo do loop vale a rodada atual (`instanceOf`). Parado, o
  clique não faz nada. **Rolagem automática** do próximo passo (`followNext`), menos
  nos 8 s depois de o visitante rolar à mão; com a página escondida pula sem animar. **No celular**: com o alarme tocando, a tela não apaga (Screen Wake Lock) e sair da página
  pergunta antes (clique em link do site, botão voltar via `hashchange` + `pushState`, `beforeunload`). **Janela
  flutuante** (pedido do usuário, 08/12/2026, como a Legenda Instantânea do Chrome): "⧉ Floating window" no painel do
  alarme abre, com Document Picture-in-Picture (só Chromium no computador; sem a API, o botão some), uma janela ~320×140
  sempre por cima: relógio, próximo passo (ícone, nome, contagem até a hora de pedir), o seguinte menor, e a cada aviso
  falado (`onSay` do `BuildAlarm`) moldura âmbar piscando + o texto dito por 5 s. Só abre com clique e o site não a
  posiciona; aparece sobre o jogo em tela cheia sem bordas/janela, não na exclusiva. Fica aberta
  (fechada, só volta com outro clique). **Quadro na página do build** (pedido do dono, 08/12/2026, no lugar do antigo
  "📱 Best on your phone", que saiu): descreve a janela (e a tela cheia sem bordas) com o checkbox "Open it when I press
  Start", **marcado por padrão** (`prefs.float`); marcado, o clique no Start abre a janela (o Start é o clique que a API
  pede). Sem a API, o quadro não aparece. Os estilos são o `styles.css` ligado de novo (`<link>`, a CSP não deixa `<style>`),
  classes `body.pip`/`.pip-*`. Tem só **Start** (some com o alarme tocando: um clique perdido num Stop sobre o jogo zeraria
  o relógio). Fechar a janela (`pagehide`) volta o botão; sair da página do build a fecha.
- **Ícones de bases e upgrades**: o `icon_name` de ability/upgrade fica em `<x>_bag.ui_info.icon_name`; o índice guarda
  isso (`BlueprintIndexBuilder.FindIconInBag`), `UnitCatalog.BuildingIcons` dá o ícone por base (pasta da facção antes
  de `common/`) e `UpgradeCatalogEntry.IconName` o do upgrade. No site vão em `FactionCatalog.Icons`, com ⌂/▲ no canto.
- **Retratos**: não há política da Relic/SEGA permitindo arte do jogo em fan site. Local: `Site:LocalGameIcons`
  (default true) mostra o retrato lido do jogo instalado na máquina do servidor (`GameIconStore`, `GET /icons?name=` só
  aceita `icon_name` do catálogo). **Publicado: ligados** (decisão do dono; o risco de um pedido de remoção é dele).
  Como: `--export-catalog <arquivo> --portraits <pasta>` grava cada retrato do catálogo como PNG (nome = 16 hex do
  SHA-256 do `icon_name`) e troca as URLs para `/portraits/<arquivo>`; o deploy exporta para `app/wwwroot/portraits`
  (~380 arquivos, ~11 MB, dentro da imagem, cache de 1 semana), então o PC que publica precisa do jogo instalado.
  Retrato que o jogo não dá sai do catálogo (fica o selo). `-NoPortraits` volta ao selo colorido. Nunca no repo:
  `publish/` está no `.gitignore`.

### Dados do jogo no catálogo (`Coh3Builds.GameData.BlueprintLookup`)

- **Unidades** (`UnitCatalog`): squads da raça (infantaria/armas de apoio/veículos, sem variantes
  sp/campaign/ai/hoff, sem squads auxiliares "Reinforce"/"Veterancy", placeholders com "!" e emplacements, um por
  nome). **British usa a pasta `british_africa`** (onde estão os squads do multiplayer); abilities de `british` servem
  `british_africa`.
- **Custo** (`UnitCost`): manpower, fuel, munitions, pop, tempo de build e `Source`. `production` (um prédio em
  `races/` lista o squad em `spawn_items`; `hoff/` não conta) = soma de `num` × entidade do `squad_loadout_ext`
  (`cost_ext.time_cost`, `population_ext`) + `personnel_pop` do squad + `item_cost_adjustment` do prédio, arredondado;
  `callIn` = `cost_to_player` da ability de **mesmo nome** e mesma facção, sem tempo de build (ignora
  `archetypes`/`cut`); `loadout` = só uma estimativa. Entre squads de mesmo nome, ganha o que um prédio produz.
  **Armadilha**: o `item_cost_adjustment` faz parte do preço (17-pounder = caminhão + ajuste do prédio).
- **Bases** (`UnitCatalog.Buildings`): abilities/upgrades "Construct ..." da pasta da raça (sem o prefixo) e os
  upgrades "... Bunker", sem variantes hoff/campaign. Nos replays: `UseAbility "Construct X"` (ou `BuildGlobalUpgrade`).
  Emplacements do engenheiro (sacos de areia, ninhos de MG, minas) vêm sem pbgid e não entram.
- **Upgrades** (`UpgradeCatalog`): a pasta `<raça>/research` de `upgrade.json` (British Africa junta a de `british`),
  com custo e `ResearchSeconds`; sem placeholders "!" e o que já é base. **De esquadrão**: `UpgradeCatalog.ForSquad` lê
  o `squad_upgrade_ext` de cada squad (o mesmo nome pode ter preços diferentes em squads diferentes). Nos replays,
  upgrade de esquadrão vem como `SCMD_Upgrade` sem pbgid.
- **Battlegroups** (`BattlegroupCatalog`): a árvore de `upgrade.json` (`<raça>/battlegroups/<pasta>`, na própria pasta
  ou em `left`/`right`): custo em CP, pré-requisitos e exclusões; `Legal` deixa só a ordem que o jogo permite.
  `UnitsWith` tira o que só **outro** battlegroup dá (call-ins da pasta dele e squads cuja produção exige um upgrade
  dele). **Squad que um prédio produz não sai** só porque outro battlegroup também o traz por call-in
  (`Battlegroup.ProductionGated`). Call-ins com outro nome (ex.: "Towed ML 4.2-inch Heavy Mortar" →
  "ML 4.2-inch Heavy Mortar Team") são casados pelo squad que a ability referencia (`Battlegroup.CallIns`). Sem nome no
  `screen_name`, ou com nome repetido, vale o nome da pasta.
- **Retratos do jogo instalado** (`GameAssets`): o `icon_name` do sbps é `ui/icons/<icon_name>.rrtex` dentro de
  `anvil/archives/UI.sga`. `SgaArchive` lê o índice do .sga **só leitura** (layout portado do `ArchiveReader` do
  AOEMods.Essence, MIT — o pacote NuGet não é usado). `RrtexDecoder` decodifica o RRTEX (formato do
  coh3-image-extractor, MIT): TMAN = 7 ints (versão, largura, altura, ?, ?, compressão 28=BC7/22=BC3/18-19=BC1, mips) +
  1 byte + int + nº de chunks + pares (descomprimido, comprimido); TDAT = int + chunks zlib; depois um header de mip de
  16 bytes e os blocos BC (BCnEncoder.Net, MIT). `PngWriter` grava PNG RGBA. Cache em `%LOCALAPPDATA%\coh3-scout\icons\`.
  A pasta do jogo vem de `Game:InstallPath` ou das bibliotecas Steam do `libraryfolders.vdf` (`GameInstallLocator`).

## Hospedagem

O site roda num serviço que escala a zero, com Firestore, atrás de um Cloudflare Worker que serve o domínio. O CI/CD e a
configuração de infraestrutura ficam num repositório **privado** à parte: este repositório tem só o código e um workflow de testes
(`.github/workflows/tests.yml`, pedido do dono em 25/12/2026): a cada pull request roda `dotnet test` (Windows) e os testes
do Firestore com o emulador (Linux; falha se algum for ignorado), **sem segredos** (decisão do dono: nenhum secret neste
repositório público) e com token só de leitura. **O deploy não dispara com o merge aqui**: o workflow privado roda sob
demanda (`gh workflow run deploy.yml --repo frodoeric/coh3-builds-deploy`), num push lá, ou uma vez por dia quando a
`main` daqui mudou; ele roda os mesmos testes antes de publicar.

- **Catálogo em arquivo**: `--export-catalog <arquivo>` grava o catálogo (~100 KB) e, ao lado, `pbgids.json` (nomes dos
  pbgids para importar replays), e sai; com `Site:CatalogFile` o site lê esses arquivos e nunca baixa o `coh3-data`
  (~64 MB de memória, partida em ~1 s; `Site:BlueprintMapFile` aponta outro `pbgids.json`). `--portraits <pasta>` exporta também os retratos (precisa do jogo instalado).
- **Armazenamento** (`IBuildStore`): `BuildStore` (SQLite, local) e `FirestoreBuildStore` (`Site:Store` = `firestore`,
  `Site:FirestoreProject`): coleção `builds` (passos num JSON só; contagem de likes no documento) e subcoleção
  `builds/{id}/likes`. Like/unlike/edição em **transação**. `FirestoreBuildStoreTests` roda o `BuildStoreContract` só
  com emulador:
  `docker run -d -p 8085:8085 gcr.io/google.com/cloudsdktool/google-cloud-cli:emulators gcloud emulators firestore start --host-port=0.0.0.0:8085`
  e `FIRESTORE_EMULATOR_HOST=localhost:8085`.
- **Proxy**: `Site:BehindProxy` liga `UseForwardedHeaders` com `ForwardLimit = 1` — vale a última entrada do
  `X-Forwarded-For`, a que o front-end da hospedagem acrescenta.
- **Domínio e IP do visitante** (`EdgeProxy`): atrás do Worker, a hospedagem vê o IP da Cloudflare. O Worker manda o do
  visitante em `X-Client-IP`, e o site só acredita nele (`Site:EdgeZone` = `coh3builds.com`) quando `CF-Worker` = a zona
  (a Cloudflare põe esse cabeçalho e um Worker não muda) **e** a conexão vem das faixas publicadas da Cloudflare (lista
  fixa no código). Se a Cloudflare mudar as faixas, o log avisa.
- **Armadilhas já vistas**: a chave dos likes (`Site:LikeKey`, base64) pode chegar com BOM/quebra de linha de um secret
  gravado no Windows — `ParseLikeKey` tira; com CPU só durante requisição, a tarefa que semeia os builds de base só anda
  quando chega uma requisição; um `PUT` sem corpo precisa de `Content-Length: 0` em alguns front-ends.

## Parser de replay (`tools/replay-cli`)

- Depende só do crate [`vault`](https://github.com/ryantaylor/vault) (MIT), **versão fixada em `=11.0.1`** no
  `Cargo.toml` — nunca usar `^`/`~` aqui: uma atualização do `vault` pode mudar o shape do JSON serializado sem aviso.
- A maioria dos comandos cai no variante genérico `Unknown`, que só carrega `{ tick, index, action_type }` — **sem
  pbgid**: upgrades de território, `SCMD_Upgrade` (upgrade de esquadrão), emplacements. Para esses só sabemos
  **quando**, não **qual**.
- O sinal estruturado do build order é `BuildSquad` (`{ tick, index, pbgid, source_identifier }`), mais
  `BuildGlobalUpgrade`, `SelectBattlegroup(Ability)` e `UseBattlegroupAbility`/`UseAbility`. Existem também
  `CancelProduction`/`CancelConstruction` estruturados.
- **`ReplayBuildOrder`** (`Coh3Builds.GameData.Preprocessing`, determinístico): tira ruído de câmera/bookkeeping
  (`DCMD_CameraTrack`, `DCMD_COUNT`), monta o build order nomeado de cada jogador (via `IBlueprintNameResolver`; nome
  desconhecido vira `pbgid:<n>`), tempos a **8 ticks/s** (`TicksPerSecond`, convenção do motor, não confirmada
  oficialmente para o CoH3), `IsUnitProduction` para `BuildSquad` e call-ins de battlegroup
  (`cost_to_player.popcap > 0`, `BlueprintIndexEntry.CallsInUnit`), desbloqueio de battlegroup com o prefixo
  `UnlockPrefix` ("Battlegroup unlock: ", porque tem o mesmo nome do que desbloqueia) e o modo (`GameMode`: "2v2", ou
  "2v1" para times desiguais, IA incluída).
  **Unidades e upgrades cancelados na fila** (`CancelledQueueItems`): o `CancelProduction` traz `source_identifier` (o
  prédio) e `queue_index`, que **não** é a posição na fila atual: conta, a partir de 1, cada `BuildSquad` e
  `BuildGlobalUpgrade` enfileirado naquele prédio desde o início. Conferido em 149 cancelamentos reais (todos apontam
  para um item de no máximo 60 s antes). O item cancelado sai do build order.
  **Ordem de construção cancelada** (`DropCancelledConstructions`): o `CancelConstruction` só traz o id da construção
  no mapa, então sai a ordem seguida de cancelamento e de nova ordem da mesma base em até 60 s (um 2º bunker igual sem
  cancelamento fica).
- `matchhistory_id` é `null` fora de automatch, `battlegroup` é `null` se o jogador nunca escolheu, `steam_id`/
  `profile_id` são `null` para a CPU, e `AITakeover` só tem `tick`. Formato inesperado vira `ReplayParseException`.
- O `timestamp` do replay **não tem formato garantido** (`dd/MM` ou `MM/dd` conforme o locale de quem gravou):
  `ReplayData.Timestamp` fica como `string` bruta — nunca fazer `DateTime.Parse` ingênuo nele.
- `cohlib` (outra lib do mesmo autor) foi **descartado**: não tem `LICENSE` ("todos os direitos reservados" por
  padrão). A classificação do build order é feita em C#.

## Tabela de blueprint IDs (pbgid → nome)

- **Fonte**: [`cohstats/coh3-data`](https://github.com/cohstats/coh3-data) (MIT, copyright COH Stats 2023):
  `ebps.json`, `sbps.json`, `upgrade.json`, `abilities.json` e `locales/en-locstring.json` (~40k strings; o
  `locstring.json` da raiz, ~11k, é fallback). Tags `v<patch>-<revisão>` (ex. `v3.0.4-1`), servidas em
  `https://data.coh3stats.com/cohstats/coh3-data/<tag>/data/<arquivo>`.
- O `.rec` não carrega a versão semver, só um **build number interno** (ex.: `50313`), e não existe tabela pública build
  number → semver. **Decisão**: `CohDataBlueprintNameResolver` sempre usa a tag **mais recente** e marca
  `IsExactPatchMatch = false`.
- **Fallback de nome**: quando o locstring não tem o pbgid, usa o nome técnico do blueprint (ex.: `polish_cavalry_uk`).
- **Armadilha**: um squad tem vários `screen_name` (o `squad_reinforce_ext` diz "Reinforce" e vem antes do
  `squad_ui_ext`), então a extensão cujo `template_reference` termina em `ui_ext` é procurada primeiro.
- **Cache de dois níveis**: os JSONs brutos em `%LOCALAPPDATA%\coh3-scout\coh3-data\<tag>\` (~230 MB) e um mapa achatado
  `pbgid-map-v6-<tag>.json` em `%LOCALAPPDATA%\coh3-scout\blueprint-cache\`. O `v6` é a versão das regras de scan
  (`FlattenedCachePrefix`): **suba esse número sempre que mudar como o índice é montado**, senão um mapa velho continua
  sendo reusado.
- **Rate limit do GitHub**: a tag mais recente vem da API do GitHub sem autenticação (60 req/hora por IP). Se falhar,
  cai para a tag mais recente já cacheada, com aviso; só lança erro sem cache nenhum. Resolver a tag **uma vez por
  instância** do resolver.
- **Fase futura (adiada)**: mapear o `Timestamp` contra uma tabela própria de datas de patch para usar a tag exata (a
  técnica do coh3stats, GPL-3.0 — só a técnica, nunca código/tabela de lá). Depende de resolver a ambiguidade
  `dd/MM`/`MM/dd`.

## Licenças de terceiros em uso

| Dependência | Licença | Uso |
|---|---|---|
| `vault` (Rust) | MIT | parsing do `.rec` em `tools/replay-cli` |
| `cohstats/coh3-data` | MIT | tabela pbgid → nome e catálogo, por patch |
| `BCnEncoder.Net` (.NET) | MIT | decodificar BC7/BC3/BC1 dos ícones do jogo (`RrtexDecoder`) |
| `Google.Cloud.Firestore` (.NET) | Apache-2.0 | armazenamento no ar |
| `Microsoft.Data.Sqlite` (.NET) | MIT | armazenamento local |
| `AOEMods.Essence` | MIT | **não é dependência** — só portamos o layout do índice .sga para `SgaArchive` |
| `cohstats/coh3-image-extractor` | MIT | **não é dependência** — referência do formato RRTEX |
| arte do jogo (Relic/SEGA) | proprietária | lida do `UI.sga` do jogo instalado; nunca no repositório |
| `cohlib` | nenhuma declarada | **não usar** |
| `coh3-stats` (site, cohstats) | GPL-3.0 | **não é dependência** — só a técnica de data→patch, sem copiar código |

## Privacidade

- Replays enviados ao site são lidos e apagados na hora; os nomes voltam só para quem enviou. Nada de IP guardado:
  só HMACs (likes, rede de quem criou um build).
- Não logar nomes, e-mails, Steam IDs, profile ids, senhas, tokens, links de e-mail (só um servidor local os loga, ver "E-mail da conta") nem texto do formulário de contato. O
  e-mail da conta é privado: só o dono o vê (`/api/account/me`).
- Nada de nome de jogador real nos `alarm-builds/` nem nos testes; nenhum `.rec`, catálogo exportado ou retrato no
  repositório.
