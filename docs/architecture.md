# Architecture: where things live and why

Read this when you need to find code or understand a rule. Not loaded by default (see CLAUDE.md).

## Map
| Path | What |
|---|---|
| `Models/` | `Course`, `Order`, `Invoice`, `Account` (DB entities); `Plan`/`Plans`, `Countries` (fixed lists in code) |
| `Data/AppDbContext.cs` | `IdentityDbContext`; unique indexes on `Invoice.Number` and `Invoice.OrderId` |
| `Data/CourseCsvImporter.cs` | Loads `Data/Seed/course-catalogue.csv` (export of the full 60-course xlsx) at every start: update by title, Ids kept, nothing deleted; cleans messy values, logs fixes for new/changed rows only (#31). Courses changed in Admin (`EditedInAdmin`: status, level, lessons) are skipped (#78) |
| `docs/analysis/` | Analysis evidence, e.g. course catalogue vs Vimeo vs old website (`course-catalogue-crosscheck.mjs`, read-only) |
| `Data/AdminSeeder.cs` | Creates Admin role + admin users from config `SeedAdmins:N:Email/Password` (**user-secrets**) |
| `Services/PaymentService.cs` | `MarkPaidAsync`: paid → invoice (number + VAT, snapshot) → account, in ONE SaveChanges |
| `Services/StripeService.cs` | Stripe Checkout REST (typed HttpClient, no package): create session, `SyncAsync` re-fetches status → `MarkPaidAsync`. Webhook `POST /webhooks/stripe` in Program.cs. Replaced Mollie (ADR 0003) |
| `Services/N8nNotifier.cs` | Events `invoice.created`, `customer.disabled`, `customer.erased` (#94), `staff.offboarded` / `staff.onboarded` (#95), `ticket.replied` (#96), `newsletter.mail` (#87: to, subject, text written by the site) to the n8n webhook. Never throws (staff events return false = n8n not reached). See `docs/n8n.md` |
| `Services/LoginEmailSender.cs` | Identity's `IEmailSender` (Forgot password, Change e-mail): straight over SMTP (`Smtp:Host/Port/From`, `System.Net.Mail`), NOT via n8n (#27). Our wording lives here. Never throws; SMTP down → log + TempData `LoginEmailNotSent` (shown by `_Flash`, only when logged in) |
| `Services/RenewalReminders.cs`, `Api/AutomationApi.cs` | Renewal reminders for n8n: `GET /api/automation/expiring?days=14`, `POST /api/automation/reminded`; #95 n8n's report line: `POST /api/automation/staff-changes/{id}/steps` (header `X-LoopCasts-Secret` = `N8n:Secret`) |
| `docs/decisions/` | ADRs (0004: Stripe webhook direct, no Event Grid; **0006: agents propose, people approve**, replaces 0001 rule 8 for agents). **0001 n8n or code**: code = money, data, security, must-always-work; n8n = outside services, schedules, notifications, texts the business changes, AI. Check it before placing a new automation |
| `docker-compose.yml`, `n8n/` | Local n8n + Mailpit (only mail server, SMTP also on `localhost:1025` for the site); workflows "LoopCasts e-mails" + "Renewal reminder" as JSON. `.env` = `LOOPCASTS_SECRET` (git-ignored). See `docs/n8n.md` |
| `Api/PublicApi.cs`, `Pages/Shared/_Chat.cshtml` | Chat assistant (#22): public read-only `/api/public/courses|plans|faq` for the n8n "LoopCasts assistant" (Groq `openai/gpt-oss-120b`; was Gemini); widget only when `Chat:Url` is set. FAQ/prompt in `n8n/knowledge/`, eval in `n8n/eval/` + `docs/ai-evaluation.md`. Only public data goes to the model |
| `Services/VatCalculator.cs` | Handbook VAT rules (BE 21%, EU private 21%, EU company with VIES-valid VAT nr 0% reverse charge, non-EU 0%) |
| `Services/VatNumber.cs`, `Services/ViesClient.cs` | VAT number format + BE checksum; EU VIES check (`Vies:BaseUrl`, test service in Development). VIES down → 21% + "not verified" (ADR 0002, #33) |
| `Services/StaffService.cs`, `Pages/Admin/People` | Staff logins (#90): roles Admin, Finance, Support, Content, Marketing, IT; **the one page → department map** (`PageDepartments`, applied to every /Admin page in `Program.cs`; not listed = Admin only); handbook team seeded once without passwords (`AdminSeeder`); People = invite (setup link), departments, access off (lockout + security stamp, 1-min check) |
| `Services/Audit.cs`, `Services/Approvals.cs`, `Pages/Admin/Audit`, `Pages/Admin/Approvals` | #91, ADR 0006: append-only `AuditEntry` (`AppDbContext` refuses changes/deletes; e-mail addresses in `Result` masked, #94); `Proposal` + **the action catalogue** (type → department, check, run, describe). Agents/MCP only propose; the department approves; the site re-checks and runs it once (`Status` = concurrency token); 7-day expiry |
| `Services/Agents/`, `Pages/Admin/Agents` | #104, ADR 0006: in-app agents as code (`AgentDef`: department, owner, instructions, trigger, allowed actions). `AgentRunner` (background, checks every minute; events via `Raise`; runs stored in `AgentRun`, never overlapping). `AgentContext` = read the db, `ProposeAsync` (own actions only), `TextAsync` (template + optional polish, `TextPolish`, key `Anthropic:ApiKey`, model `Anthropic:Model`), `ReadMcpAsync` (`McpReader`, `Agents:Mcp:<server>:Url/Tools/Key/KeyHeader`). First agent: `ContentAgent` (publish ready drafts; #100: a template lesson outline for courses without lessons, action `course.lessons`, max `PerRun` a day, approved lessons = "being generated", rules in `CourseCatalogue.CheckDrafts`). `CustomerServiceAgent` (#98, Lotte): on event `TicketNew` (raised by `/Contact` and an answer on /My; an event during a run = one more run after it) + daily 08:30; rules in `Assess` (category, confidence, angry, refund: one pure function the ticket page and dashboard use too, so no flag is stored); a draft = proposal `ticket.reply` (payload `Tickets.Draft`), unclear or angry = "needs a person". `FinanceAgent` (#99, Marieke): daily 08:00; each Stripe mismatch + its cause (`Finance.CauseAsync`), a payment whose order stayed unpaid = proposal `order.markpaid` (approve → `PaymentService.MarkPaidAsync` in `After`); the first run after a week ended mails last week's summary (`Finance.WeekAsync`/`Lines`) via `AgentContext.ReportAsync` (n8n `agent.report` to the agent's department + Admin, once per subject: audit `agent.report`). `AgentContext.AskedAsync` = not asked again while waiting or for a week after a "no". `SecurityAgent` (#101, Tom): daily 07:30, `FindAsync` = six rules with a severity (unused access 30+ days, offboarded but still on, department changes 24 h, `login.lockout`, MCP keys 90+ days from audit `mcp.keys` = fingerprints written at start-up by `McpScopes.RecordKeysAsync`, staff actions outside Mon-Fri 08:00-18:00); proposes only `staff.offboard` (never for an Admin), one mail a day to IT + Admin or "all clear"; a High finding raises `SecurityHigh`. `CoderAgent` (#106, Tom): daily 09:00 + events `AgentFailed` (the runner, after a failed run is saved), `SecurityHigh`, `StripeSyncFailed` (`FinanceSyncService`), `TicketNew` (an event run without a problem doesn't read GitHub); app problems (`ProblemsAsync`: ids, agent names, rule names and admin paths only, public repo) become user-story issue drafts with a hidden source marker (duplicate guard); the board: closed issue not in Done, same title, 60+ days untouched; never an item #103 mentions. Actions `github.issue`/`github.done`/`github.close` (IT or Admin approves; `After` checks GitHub again, the reason too: stale = untouched since, duplicate = the older one still open with the same title; then does it, audit `github.created`/`moved`/`closed` with the link). `Services/GitHub.cs` = REST (issues; public reads need no token) + GraphQL (board, `GitHub:Project`); `GitHub:Repo` in appsettings, `GitHub:Token` only as a secret; the agent reads issues through MCP when `Agents:Mcp:github` is set (an answer it can't fully read falls back to REST). `MarketingAgent` (#102, Yasmine): daily 09:30, from the first Monday of a month (Brussels; Run now / Dry run: any day) once that month (`AlreadyAsync`: none sent, no draft waiting or rejected); `GatherAsync` = live courses published since the last `SentNewsletter` (first time: 31 days) + the first lesson of the newest one; `Compose` = plain text with prices from `Plans` incl. 21% VAT (`VatCalculator`); only the opening goes through the polish (a number in it → the template). Action `newsletter.send` (Marketing approves → `After` = `Newsletter.SendAsync`; "Change it first" = `/Admin/Newsletter?draft=<id>`, sending there settles it). A week after a newsletter: one `ReportAsync` with `Newsletter.StatsAsync` (sent, unsubscribes in the 7 days after) + `Suggestion` (rules). `AgentContext.Signal` = raise an app event (not in a dry run). **Dry run** (#100, demos): the run happens, proposals only go to its log. An action's `Details` = what the approver sees on the card. Status JSON: `/Admin/Agents?handler=Status` |
| `Services/MemberService.cs` | Customer logins: Identity user, role **Member**, no password → password-setup code. Account name (#88) = Identity user claim `name` (no own table); first paid order sets it once, Account settings changes it |
| `Services/CustomerData.cs` | "Which rows belong to this e-mail?" in one place (used by /My and /Invoice) |
| `Services/StaffChanges.cs`, `Pages/Admin/StaffChange`, `n8n/workflows/staff-changes.json` | #95: Offboard (People): login off + new stamp, staff roles removed, MCP keys of their departments refused (`RevokedMcpKeys`: SHA-256 fingerprint, `McpScopes.Department`), report `StaffChange` + steps; Onboard = the #90 invite + report (a returning login is switched on again). n8n removes/invites the n8n user and reports its line back. Also proposal `staff.offboard` (Admin) / MCP `propose_offboard_staff` |
| `Services/Newsletter.cs`, `Pages/Newsletter`, `Pages/Admin/Newsletter` | #87: footer form (`_Layout`) → `/Newsletter` (POST shares /Contact's rate limit) → confirmation mail; `/Newsletter/Confirm?token=` (double opt-in: a button that POSTs, so a mail scanner that opens links confirms nothing), `/Newsletter/Unsubscribe?token=` (one click, no login). `NewsletterSubscriber` = address, dates and a random 32-hex link key only; one confirmation mail per address a day; the same answer for every address. Admin › Newsletter (Marketing + Admin; Send asks first, `data-confirm` in site.js): plain text to the confirmed, not unsubscribed, not disabled (#94) subscribers, each mail ends with its own unsubscribe link; history `SentNewsletter` (#102 reads it), audit `newsletter.send`. Erase (#94) removes the address |
| `Services/Tickets.cs`, `Pages/Contact`, `Pages/Admin/Tickets` + `Ticket` | #96: support tickets. `/Contact` (public, rate limit 5 per 10 min per IP: `Tickets.ContactLimit`; card/bank numbers masked: `Tickets.Mask`, the #76 pattern) and the chat's "Ask a person" (`/Contact?from=chat&q=…`, set in n8n's Check answer) open a `Ticket`; Support answers on the ticket page (stored, then mailed via n8n `ticket.replied`; n8n down = only on /My); the customer reads and answers on /My (back to New). Audit: id + status, never text (`ticket.*` proposals keep their reason off the audit too). #98: an agent's draft waits in Approvals (card shows the text, link to edit it on the ticket); the ticket page puts it in the reply box, and a reply typed there settles it (`Approvals.SettleAsync`), a customer's answer expires it (the agent drafts again), Erase clears its text; refund questions = a "needs attention" line for Finance (Admin). Erase deletes them, an e-mail change moves them (`CustomerData.MoveToEmailAsync`). Dashboard: "Open tickets" + "unanswered > 24 h" |
| `Services/Finance.cs`, `Pages/Admin/Finance` | #97: Finance page. `FinanceSyncService` (start + every 24 h, only with a Stripe key) copies this site's paid Checkout sessions and their refunds into `StripeTransaction` (unique `StripeId`; "this site" = `success_url` host = `App:BaseUrl`, because the laptop and live share one Stripe test account). `Reconcile` = payment without invoice, amount differs, invoice without payment, refund without credit note → list on the page + one dashboard item. Income per month (incl./excl. VAT, VAT due, refunds), last week vs the week before and a year earlier (#99: `WeekRows`, the same rows in the Monday mail; highlights: more refunds than usual, country `XX`/unknown, VAT number VIES didn't verify), this year vs last year (old site's imported invoices), month CSV for the accountant (`;`, BOM, cells guarded against formulas). Money math in code, cents compared as `long` |
| `Services/Office.cs`, `Pages/Admin/Office`, `wwwroot/js/office.js` | #105: the live 3D office (three.js **0.187.0** vendored in `wwwroot/lib/three/`, its README = version + npm integrity; no npm/CDN). One JSON (`/Admin/Office?handler=State`) polled every 4 s while the tab is visible: rooms (`Office.Rooms`, open work counts), people (`StaffService.ListAsync`, access on), agents (`AgentRunner.StatusAsync` + last runs; data room per agent). Instructions and links follow `StaffService.MayOpen`. The list beside it is the accessible version; phones (<720px) and reduced motion get only the list. **#123**: the floor = `wwwroot/models/isometric-office.glb` ("Isometric office" by Companion_Cube, CC BY 4.0, credit on the page + its README; 3 MB, meshopt + WebP, loaded with the vendored `wwwroot/lib/three/addons/` GLTFLoader via the page's import map in section `Head`); people and robots are voxel figures drawn in code; `AREA` in office.js = where each room is in the model (a test checks every `Office.Rooms` key has one). **#129** (swimlane board, step 1 of 4): the same JSON also has `columns` (To do, Agent working, Waiting for a human, Done today) and `lanes` (support, content, marketing, finance, approvals, it), each with agent `lights` and `cards`: `Office.CardsAsync` gathers tickets, courses without lessons, Stripe mismatches, proposals pending or decided today and newsletters sent today; `Office.Board` merges one card per item key (open work wins, a failure stays red, while a lane's agent runs its To do shows as Agent working, max `Office.Cap` per cell + `more`). Labels are references only (T-12, Order 45, course titles, staff names) |
| `Services/CustomerRemoval.cs`, `Pages/Admin/Customers` | #94: Disable (lockout + new stamp, accounts off, the ids kept in claim `customer_disabled` so Enable restores only those), Enable, Erase (GDPR: login deleted, orders/accounts anonymised, invoices kept). Team seats of a disabled buyer stay. Audit names the login id, never the e-mail. Disable is also proposal `customer.disable` (Support) / MCP `propose_disable_customer` |
| `Services/TeamSeats.cs` | Team licence: buyer adds/removes colleagues on /My (`Plan.Seats`), seat = Account on the team order |
| `Services/OldDataImport.cs` | One-time import of the old orders sheet + invoice register (clean, report, idempotent); UI `/Admin/Import` |
| `Services/OldMemberImport.cs` | One-time import of the old website's `users` table (.sql): Account (plan on the account, no order) + Member login without password. Never reads the password column |
| `Services/WorkflowThumb.cs` | Course → workflow thumbnail geometry (pure, unit-tested); drawn by `Pages/Shared/_WorkflowThumb` |
| `Models/Video.cs`, `Services/CourseCatalogue.cs` | Lessons (#63): `Video` per course (unique position, `mm:ss` duration, chapters "mm:ss Title"); `CourseCatalogue` = duration/chapter rules + `Recalculate` (course video count + duration from its lessons); since #84 also `CheckCourseAsync`/`AddCourseAsync`/`CheckLesson`/`AddLessonAsync`, shared by Admin → Courses and the MCP tools |
| `Api/McpTools.cs`, `Api/McpScopes.cs` | MCP server (#84, #93) at `/mcp` (SDK `ModelContextProtocol.AspNetCore`, stateless HTTP). One key per client (`Mcp:Clients:<scope>:Key`, header `X-LoopCasts-Mcp-Key`; old `Mcp:Key` = content); `McpScopes.Tools` = which client sees which tool (list + call filters; other tool = "Forbidden" + audit `mcp.refused`; every call audit `mcp.call`). Tools call the site's code (`CourseCatalogue`, `CustomerData`, `Dashboard`, `Approvals`); changes = `propose_*` → Admin › Approvals, proposer `mcp: <scope>` from the key. Table + connect: `docs/mcp.md` |
| `Pages/Lesson` | Lesson page (#62): `/Lesson/{courseId}/{n}`, illustrated presenter + fake progress through the chapters (nothing stored, no external service). Access = `CustomerData.CanWatchAsync` (`Subscription.Opens`, same rule as the Lessons list on /My); no access → 403 message |
| `Services/LoginCookie.cs` | Login lifetime (#66): 1 h sliding, also for "Keep me logged in" |
| `Services/LoginLockout.cs` | #101: `LoopCastsSignInManager` = Identity's sign-in with lockout for passwords too (5 wrong in a row → 5 min, the Lockout page); the moment a login locks → audit `login.lockout` (login id only) |
| `Services/AccountExpiry.cs` | Deactivates accounts past `EndsOn`; `ExpireAccountsService` runs it at startup + every 24h |
| `Pages/` | Index, Courses, Pricing, Order (form; single course priced by level, #68), Pay (Stripe; mock only in Development without a key, #60), OrderThanks |
| `tests/LoopCastsWeb.Tests/` | xUnit tests; `TestDb.Create()` = SQLite in-memory `AppDbContext` |
| `.github/workflows/ci.yml` | build + test on every PR and on main |
| `.github/workflows/deploy.yml` | after green CI on main → Azure App Service (inactive until set up, `docs/deploy-azure.md`) |
| `docs/specs/`, `docs/log/` | active spec (merged ones in `docs/specs/done/`); agent log per month (append only) |
| `Pages/My`, `Pages/Invoice` | Logged-in customer: subscriptions + invoices; printable invoice (own only, Admin all) |
| `Pages/Shared/` | `_Layout`, `_Logo`, `_CourseCard`, `_WorkflowThumb`, `_PersonChip`, `_SupportLine`, `_Progress` (Order → Pay → Done), `_LoginPartial` (whole right side of the nav: links, account menu, phone sheet; keep the name, the Identity UI looks for it) |
| `Areas/Identity/Pages/Account/` | Our views for Login, Register, Forgot/Reset password, Access denied, Lockout, LoginWith2fa/RecoveryCode (Identity package PageModels); `_Flash` = status messages in our words; own `ConfirmEmailChange` PageModel (moves orders/seats to the new e-mail) |
| `Areas/Identity/Pages/Account/Manage/` | Account settings (`_ManageLayout`): Name and e-mail (own `IndexModel`: account name, #88), Password, Two-factor login, Your data. No username/phone |
| `Pages/Admin/` | Dashboard `Index` (#92: tiles + needs attention, numbers in `Services/Dashboard.cs`, Brussels months), Orders (mark paid = fallback for bank transfers), Customers + Customer (#94), Tickets + Ticket (#96), Courses + Course (lessons, #63), Invoices & accounts, Import, People (#90), Approvals + Audit (#91), Agents (#104). Who opens what: `StaffService.PageDepartments`; the side nav groups: `StaffService.Navigation` (drawn once in `_AdminLayout` → `_AdminNav`; a test fails when a page is missing). List filters = GET parameters (`_ListSearch`, `_FilterLinks`), checked in each page model |

## Flow
Pricing → `/Order?plan=…` (validation, VAT number check, company fields only for companies, team licence = company only)
→ `/Pay?id=&key=` (mock payment, or Stripe when configured) → `PaymentService.MarkPaidAsync` → `/OrderThanks?id=&key=`
(invoice nr, access end date, "Set your password" link on the e-mail's first paid order).
`key` = `Order.AccessKey` (random): order ids are guessable, so Pay/OrderThanks always check `Order.Opens(key)`.

## Design rules
- **Snapshots**: `Order.Price`, `Order.CreatedAt`, all `Invoice.Billing*`/amount/VAT-check fields are copies at that
  moment and never change. Live data (`Plans`, later `Customer`) may change.
- **One place for "order paid"**: always `PaymentService.MarkPaidAsync` (mock checkout, admin button, Stripe). Idempotent.
- **No proof, no 0% VAT**: `VatCalculator` gives reverse charge only with `VatCheck.Valid` (ADR 0002).
- Money is `decimal` (TEXT in SQLite). Dates without time are `DateOnly`. Times are UTC.
- `Program.cs` applies migrations at startup. Post-Redirect-Get after every POST.
- Where an automation runs (code or n8n): ADR 0001.

## Known limits (by area)
- **E-mail live** (#64): login e-mails go over SMTP to the **Mailtrap sandbox** (a hosted Mailpit: every mail lands
  in its inbox, nobody real gets mail). `Smtp:User` set → login + TLS. Invoice and reminder mails go via n8n, which
  still runs on Koze's laptop: plan = host n8n; demo fallback = Tailscale Funnel to the laptop. Real users later →
  a real provider is only `Smtp__*` settings.
  Set-password link: on OrderThanks for the first paid order only, and e-mailed via n8n when `N8n:WebhookUrl` is set.
- **Stripe** (#53): active only with `Stripe:SecretKey` (sk_test_…). No key: /Pay is the mock in Development only;
  elsewhere it refuses payment and asks for a bank transfer, order stays unpaid (#60).
  Webhook endpoint is set in the Stripe dashboard; without it the status is checked when the customer returns.
- **Office** (#105): an agent's walk is drawn from the poll (a run shorter than 4 s shows as a walk afterwards);
  no WebGL = the list only. three.js is ~2 MB unminified (0.187 has no .min build), served compressed and cached.
  #123: the model is 3 MB on a first visit (publish pre-compresses .js/.css, not .glb), then only an ETag check. Rooms sit at coordinates
  measured by hand (`AREA`): another model means measuring again. Robots follow aisle waypoints, so they pass behind
  walls (hidden for a moment) and can brush a chair.
- **Finance** (#97): only Stripe Checkout payments are checked (old site and bank transfers aren't). No credit notes
  yet, so every Stripe refund is listed as "make a credit note by hand". Sync looks back 1 day from the newest stored
  item; a payment made in Stripe's dashboard (no `success_url` to this site) isn't counted.
- **VAT check** (#33): "not verified" orders are not re-checked automatically; no credit notes yet.
- **Team seats** (#4): colleague setup link shown to the buyer once, only for a NEW login (else takeover risk).
  Imported old team rows (#20) are single seats without a buyer: not manageable on /My.
- **Customer** is not split out of `Order` yet (planned: `Order.CustomerId`, SCD Type 1).
- **Invoice** = printable page (browser → PDF). `Seller:Address`/`Seller:VatNumber` empty: not in the handbook.
  Monthly re-billing not built. Imported invoices (#7) keep old numbers/amounts; credit notes not modelled.
- **Privacy** (#18): "Download my data" = login data only; a customer deleting their own login keeps orders/invoices,
  not anonymised. Staff erase on request in Admin › Customers (#94, `Services/CustomerRemoval.cs`): login deleted,
  orders + accounts anonymised, tickets deleted (#96), invoices kept, Stripe Customer objects deleted (payments stay at Stripe). Authenticator setup shows key + otpauth link, no QR code (would need a package).
- **Imported members** (#20): `Account.OrderId` is null, `Account.PlanCode` holds the plan.
- **Agents** (#104): Azure F1 sleeps without visitors, so a daily run happens at the first visit after its time (once
  per day). One app instance assumed (in-memory "is running"). No `Anthropic:ApiKey` = template texts; no
  `Agents:Mcp:*` = MCP reads off. App events are raised by the issue that adds a listening agent (none yet).
  A paused agent misses its slot; resumed later the same day, it catches up at once. Run now waits for the run.
  Content agent (#100): outlines are templates (no course description exists), 5 courses a day; no presenter script field.
  Customer service agent (#98): keyword rules (EN/NL/FR), so an unusual wording goes to a person; replies in English;
  a Finance-only login sees no refund lines (it can't read tickets).
  Finance agent (#99): "mailed" = n8n accepted the event (an old workflow without the `agent.report` branch drops it,
  and that week isn't sent again); refund spike = 2+ and over twice the 12-week average; the polish only rewrites the
  opening sentence, never the numbers. Approve "mark paid" runs after the approval is saved: a failure there leaves the
  mismatch, and the agent proposes it again.
  Security agent (#101): key age counts from the first start-up that saw the key (keys set before #101: from that
  deploy); a 5-minute lockout hides that person's "never logged in" line meanwhile; a manual offboarding step is a
  reminder for 14 days (no "mark done" button yet); public holidays count as office days.
  Coder agent (#106): without `GitHub:Token` it only logs what it would propose; unauthenticated GitHub reads = 60 an
  hour per IP (a run uses 2); one page of 100 open issues and 500 board cards; "same title" = equal after lower-case and
  punctuation removed (a reworded duplicate isn't found); a bug-like ticket = keyword list (EN/NL/FR); an approved
  proposal whose GitHub step fails stays approved, with `proposal.failed` in the audit (the agent proposes it again); a
  close whose PATCH fails after its comment gets a second comment on the retry. The board (Projects v2 of a user) may
  need a classic token (`public_repo` + `project`): a token that can't read it gives "board couldn't be read" in the run log.
- **Newsletter** (#87): no `List-Unsubscribe` header (n8n's Send Email node sets no custom headers; the one-click link
  is in every mail). The unsubscribe link works on GET, so a mail scanner that opens links could unsubscribe someone
  (they subscribe again in the footer). One n8n call per subscriber while the admin waits (fine for a small list;
  a batch event past ~200). Live mails count against Mailtrap's 50 a month. Unsubscribed rows stay (the date is the proof).
  The page text is the same for every address, but a new address waits for n8n and a listed one doesn't: the response
  time can tell who is on the list (slowed by the 5-per-10-minutes limit, shared with /Contact). A confirm link
  doesn't expire. Two sends of the same subject at the very same moment can both pass the 1-hour guard.
  Marketing agent (#102): "unsubscribed in the week after" counts every unsubscribe in those 7 days (no opens or
  clicks are tracked); a waiting or rejected draft = no other draft that month, a failed, expired or unsent (n8n) one is
  drafted again on the next run; a course published on the day of the last newsletter, after it went out, isn't in the
  next one; approving sends while the approver waits; the approval card says "Approved" even when n8n then refuses
  (the audit log has `proposal.failed`).
- **Login lockout** (#101): 5 wrong passwords lock a login for 5 minutes, customers too. Anyone who knows the e-mail
  can keep it locked by guessing (no IP throttle), and after 5 tries a real login shows the Lockout page (a hint that
  it exists). Audit: one `login.lockout` per lock, so many e-mails tried = many rows (append-only).
- **Staff changes** (#95): the site can't change App Service settings, so a revoked MCP key stays refused until someone
  sets a new value. The n8n line needs `LOOPCASTS_N8N_API_KEY` on the n8n side (else ⚠️ manual). Outside accounts
  (Stripe, GitHub, Tailscale, …) are listed as hand work, not automated.
- Not code: newsletter unsubscribe (later), password manager for `paswoorden.xlsx` (recommendation).
