# Spike A+B — toasts agregados + cache barato (sem perder mensagens)

**Status:** Spike A+B **implementados** (2026-12-17) — coalescing + summary JSON; falta smoke 15063.  
**Spike C1:** TimeTrigger 15 min **implementado** — pending flag + catch-up no foreground (sem login MD no winmd).  
**Não-objetivo C1 / fica C2:** login WA silencioso completo dentro do Background (exige exceção de arquitetura: Socket/transport no winmd).  
**Objetivo de produto:** enquanto o app está suspenso/minimizado, o utilizador **vê** atividade (toast) e no próximo arranque o foreground **não perde** o que o broker já leu; se o broker morreu, o timer pede catch-up no próximo wake.

### Quando agrega vs realtime (produto)

| Situação | Quem toasta | Comportamento |
|---|---|---|
| App **vivo** (foreground ou background in-process: keep-alive / Extended Execution, socket no processo) | `MessageFacade` / caminho foreground | **Realtime** — um toast por mensagem (fluxo existente; **não** passa por `ShowCoalesced*`) |
| App **suspenso / morto**, socket no broker (`SocketActivityTrigger`) | `WhatsAppSocketActivityTask` | **Agregado por chat** — tag estável + “tem novas mensagens” |

Regra: coalescing é **só** do out-of-process broker. Não portar `ShowCoalescedRealMessageAsync` para o caminho in-process.

---

## Invariante #1 — toast ≠ verdade

| Camada | Papel | Pode falhar / coalescer? |
|---|---|---|
| **Journal** (`broker-frame-*.bin` / UBD3) | Fonte de verdade dos frames | **Não** — at-least-once; reclaim/drain aplica |
| **Toast** | UX “há algo novo” | **Sim** — agregar / substituir / omitir corpo |
| **SQLite** | Persistência de lista/timeline | **Não no tick BG** neste spike |

Se o toast falhar ou for agregado, o journal continua. “Não perder notificações” = **não perder frames no journal** + **não silenciar o chat por completo** (ainda há um toast por chat com atividade).

O broker **já não ack** ao servidor: mesmo sem cold restore, um connect fresco re-recebe. O journal acelera o reclaim; o spike B reforça o caminho “cache → aplicar no resume”.

---

## Spike A — agregar toasts por chat

### Hoje

- `BackgroundToastPresenter.ShowRealMessage` → **um toast por mensagem real**
- `Tag`/`Group` só para *replacement* de stage-1 (`BuildToastReplacementTag(sequence)`) e reconnect (`connection`)
- Limite W10M: **Tag ≤ 16 chars**; `Group = "unison-bg"`
- Filtros já existem (notif off, groups/direct/favorites, channels)

### Destino UX

Por **chat JID** (grupo ou 1:1), enquanto a sessão BG está viva:

| # msgs reais no mesmo chat (janela BG) | Toast |
|---|---|
| 1 | Como hoje: título + preview da mensagem |
| ≥ 2 | **Um** toast: título = nome do grupo/contato; corpo = *“Novas mensagens”* / *“Grupo X tem novas mensagens”* (localized); opcionalmente anexar preview da **mais recente** na 2ª linha se couber |

Regras:

1. **Tag estável por chat** — hash/FNV do JID normalizado truncado a 16 chars (mesmo padrão SupRT / W10M). `Show` com o mesmo `Tag`+`Group` **substitui** o anterior → sem stack de N toasts.
2. Contador em memória **só na task** (ou sidecar leve em LocalSettings / ficheiro) — não precisa SQLite.
3. Reactions continuam **sem** toast (já filtradas).
4. Stage-1 generic + replace por decrypt real: o coalescer usa a **tag do chat**, não a da sequence, depois do preview real; stage-1 pode continuar com tag de sequence e ser `ClearReplacement` como hoje, depois `Show` com tag de chat.
5. Launch continua `notification=1&chat=<jid>` para abrir o chat certo.
6. Sons: 1º toast do chat toca áudio; replaces seguintes → `Silent` ou sem `<audio>` para não spammar (decisão de implementação; default **silenciar replaces**).

### Onde tocar

| Peça | Mudança |
|---|---|
| `BackgroundToastPresenter` | `ShowRealMessage` / helper `ResolveChatToastTag(jid)`; API de coalescing |
| `WhatsAppSocketActivityTask` | Depois do preview, passar JID → tag de chat; incrementar contagem |
| Novo helper puro (Domain ou Background) | `BackgroundToastCoalesce.Decide(count, isGroup, latestPreview)` → title/body |
| `.resw` (todos os locales) | `Toast_ChatHasNewMessages`, `Toast_GroupHasNewMessages` (ou uma key com `{0}`) |
| Testes | `BackgroundToastCoalesceTests` — 1 vs ≥2, group vs direct, preview mais recente |

### Código A

- `BackgroundToastCoalesce` (Domain, linked into Background)
- `BackgroundToastPresenter.ShowCoalescedRealMessageAsync`
- `WhatsAppSocketActivityTask` usa coalesce quando há `ChatJid`
- resw `Toast_ChatHasNewMessages` / `Toast_GroupHasNewMessages` (10 locales)

### Aceite A (device 15063)

- [ ] 3 msgs 1:1 do mesmo contato → **1** toast na action center, corpo “novas mensagens” (ou preview da última + hint)
- [ ] 3 msgs no mesmo grupo → **1** toast, título = grupo
- [ ] Msgs de **dois** chats → **dois** toasts (um por chat)
- [ ] Reclaim/foreground: mensagens aparecem (journal intacto) mesmo com toast coalescido
- [ ] Reaction-only sequence: sem toast; stage-1 limpo
- [ ] Notif filter off / groups-only: comportamento atual preservado

### Fora de A

- Agrupar *across* chats (“Unison: 5 chats”) — não neste spike  
- Mudar política de reconnect toast

---

## Spike B — cache barato → aplicar na próxima inicialização

### Hoje

- Frames → `BrokerFrameJournal` → reclaim via `WaTransportAdapter` / `ConnectionHandler` drain  
- Cold restore opt-in (`BrokerColdRestoreEnabled`); default = fechar socket do broker e o servidor reenvia  
- Preview Signal é clone; **não** avança ratchet autoritativo

### Destino

Enquanto o broker está dono do socket:

1. **Continuar a journalar tudo** (já faz) — zero regressão.
2. **Sidecar de resumo de notificação** (opcional, barato): por chat JID → `{ count, lastPreview, lastTitle, lastUtc, isGroup }` em JSON sob LocalFolder (ex. `broker-toast-summary.json`). Serve A (persistir coalescing se a task for morta/rearmada) e B (UI pode mostrar “pendente” se útil).
3. **No resume / connect:** drain do journal **antes** de UI pesada; **não** abrir SQLite write path dentro da Background task.
4. Se o processo morreu e cold restore está off: servidor reentrega (já é o modelo). Sidecar de toast pode ficar stale → limpar no `Open`/`Resume` bem-sucedido após drain.

### Onde tocar

| Peça | Mudança |
|---|---|
| Journal (já existe) | Nenhuma mudança de magic/formato neste spike |
| Novo `BrokerToastSummaryStore` (Background) | Read/write JSON atômico (temp → replace); falha = log, nunca bloquear journal |
| `WhatsAppSocketActivityTask` | Após toast real: upsert summary do chat |
| Foreground reclaim path | Após drain OK: `BrokerToastSummaryStore.Clear()`; opcional log `toast-summary-cleared` |
| Testes | Round-trip summary; clear after “drain”; corrupt file → empty |

### Código B

- `BrokerToastSummaryStore` (`broker-toast-summary.json`) — tally por chat na task
- Clear no reclaim (`StreamSocketWebSocketTransport.ReclaimFromBrokerAsync`) e em `ClearBrokerSessionArtifactsAsync`

### Aceite B (device)

- [ ] Suspend + N msgs no broker → resume: timeline/list atualizam (journal drain); **nada escrito em SQLite pela task**
- [ ] Matar processo com journal presente + cold restore off → connect fresco ainda recebe msgs (servidor)
- [ ] Summary JSON não impede journal se I/O falhar
- [ ] Após drain bem-sucedido, summary limpo (sem “fantasma” de toasts antigos)

### Fora de B

- Aplicar journal **direto** em SQLite no Background  
- Cold restore on-by-default (continua [Background-Broker](Background-Broker#cold-restore))

---

## Spike C — TimeTrigger wakeup (C1 feito; C2 depois)

### C1 (código atual)

| Peça | Papel |
|---|---|
| `WhatsAppPeriodicCatchUpTask` | `TimeTrigger(15)`: se sessão ligada e broker **não** é dono → `PeriodicCatchUpPending=true` |
| `PeriodicCatchUpDecision` | Gates puros (no session / broker owns / already pending / mark) |
| `SocketBrokerCoordinator` | Regista SocketActivity **e** o timer (`v673c1-r1`) |
| `PeriodicCatchUpOnWakeService` | No resume / status `open`/`connected`/`synced`: limpa flag → `EnsureConnected` → `RequestFullHistoryOnDemand` |

**Não** abre WebSocket nem faz login MD no Background. Kill-switch: `Owner` `background`/`broker` → skip.

### Aceite C1 (device)

- [ ] Com app morto e broker sem socket: após ≥15 min, `PeriodicCatchUpPending` fica true (journal `socket-broker.log` / LocalSettings)
- [ ] Abrir o app → connect + FULL history pedido (`periodic-catch-up-timer` nos diagnostics)
- [ ] Com broker dono do socket: tick **não** marca pending
- [ ] Sem sessão ligada: tick no-op

### C2 (gates feitos; login Socket no winmd ainda stub)

| Peça | Papel |
|---|---|
| `ForegroundAliveUtc` | Heartbeat enquanto o processo vive (incl. LocationKeepAlive) |
| `SkipKeepAliveAlive` | Keep-alive on + heartbeat fresco → **early return** (socket in-process já actualiza) |
| `DrainBrokerSocket` / `StartSilentConnect` | Sem processo vivo: marca `PeriodicCatchUpPending` (login MD no winmd ainda não; FG faz o trabalho) |
| Open path | `EnsureConnected` (reclaim/drain journal) + `RequestFullHistoryOnDemand` → preenche SQLite; **sem** SQLite na task BG |

Login MD silencioso completo no Background (Socket + transport) continua exceção de arquitetura — próximo commit quando a excepção for aceite no código.

---

## Ordem de implementação

```
Spike A (toasts) ✓     Spike B (cache/summary) ✓
              \               /
               \             /
                v           v
         Spike C1 — TimeTrigger pending + FG catch-up ✓
                │
                v
         (depois) Spike C2 — login silencioso no BG (arch exception)
         + smoke A/B/C1 no 15063
```

---

## Riscos

| Risco | Mitigação |
|---|---|
| Tag collision (16 chars) | Hash estável + testes de colisão em JIDs conhecidos; group fixo `unison-bg` |
| Silenciar áudio demais | 1º toast do chat com som; replaces silent |
| Summary stale após kill | Clear no Open/drain; toast UX-only |
| Dual-session no TimeTrigger | C1 só marca flag; kill-switch se broker owns; C2 ainda bloqueado |

---

## Definition of done (A+B juntos)

1. Wiki + Changelog one-liner quando o código aterrar.  
2. Testes unitários dos helpers (sem WinRT).  
3. Smoke ARM 15063: storm de msgs → 1 toast/chat + msgs no app após resume.  
4. Nenhuma referência nova a Socket/Core desde Background.  
5. Nenhuma escrita SQLite na Background task.

## Definition of done (C1)

1. Manifest `timer` + registration `TimeTrigger(15)` + pending flag + FG consumer.  
2. `PeriodicCatchUpDecision` testes verdes.  
3. Background ainda sem Socket/Core project reference.  
4. Smoke 15063: tick com broker morto → pending → open app pede FULL.

---

## Relacionado

- [Background broker](Background-Broker) — journal, reclaim, cold restore  
- SupRT `2026-10-27-background-daemon-design` — referência de tag/group por chat (NT service; **não** copiar para UWP)  
- [Migration](Migration) — cold restore opt-in
