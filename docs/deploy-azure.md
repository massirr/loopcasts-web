# Deploy to Azure App Service (Free F1, Linux)

One-time setup (`az login` first). Names are examples; the app name must be globally unique.

```bash
RG=loopcasts-rg; PLAN=loopcasts-plan; APP=loopcasts-koze; LOC=belgiumcentral  # Azure for Students allows only: belgiumcentral, spaincentral, polandcentral, austriaeast, italynorth

az group create -n $RG -l $LOC
az appservice plan create -g $RG -n $PLAN --sku F1 --is-linux
az webapp create -g $RG -p $PLAN -n $APP --runtime "DOTNETCORE:10.0"
az webapp update -g $RG -n $APP --https-only true

# Settings (= user-secrets on the server). Values typed by you, never committed.
az webapp config appsettings set -g $RG -n $APP --settings \
  "ConnectionStrings__Default=Data Source=/home/data/loopcasts.db" \
  "App__BaseUrl=https://$APP.azurewebsites.net" \
  "ASPNETCORE_FORWARDEDHEADERS_ENABLED=true" "WEBSITE_RUN_FROM_PACKAGE=1" \
  "SeedAdmins__0__Email=<you@…>" "SeedAdmins__0__Password=<strong password>"
# later: Stripe__SecretKey (+ webhook https://$APP.azurewebsites.net/webhooks/stripe in the Stripe dashboard)
# n8n on the Hermes VM (#158, ADR 0009): N8n__WebhookUrl, N8n__Secret, Chat__Url → docs/n8n.md §6

# Login e-mails (#64): Mailtrap Email Testing sandbox = a hosted Mailpit, nothing reaches a real inbox.
# Values: Mailtrap → Sandboxes → your inbox → Integration → SMTP. A user name switches on login + TLS (STARTTLS).
# The password ends up in shell history: or type it in Portal → Environment variables instead.
az webapp config appsettings set -g $RG -n $APP --settings \
  "Smtp__Host=sandbox.smtp.mailtrap.io" "Smtp__Port=2525" "Smtp__From=LoopCasts <support@loopcasts.example>" \
  "Smtp__User=<from Mailtrap>" "Smtp__Password=<from Mailtrap>"

# Company details (#218): shown in the footer bar and on invoices. Public data, not secrets. LoopCasts is fictional:
# keep these clearly made up (BE0000000000 fails the VAT check digits, so it can never be a real company's number).
az webapp config appsettings set -g $RG -n $APP --settings \
  "Seller__Address=Voorbeeldstraat 1, 9000 Gent, Belgium" "Seller__VatNumber=BE0000000000"

# GitHub Actions deploy (publish profile needs basic-auth publishing enabled)
az resource update -g $RG --namespace Microsoft.Web --resource-type basicPublishingCredentialsPolicies \
  --parent sites/$APP -n scm --set properties.allow=true
az webapp deployment list-publishing-profiles -g $RG -n $APP --xml | gh secret set AZURE_WEBAPP_PUBLISH_PROFILE
gh variable set AZURE_WEBAPP_NAME --body $APP
```

After that every green CI run on `main` deploys (`.github/workflows/deploy.yml`).
Re-run manually: GitHub → Actions → Deploy → Re-run.

## Notes
- **Database:** `/home/data/loopcasts.db` is on persistent storage; migrations run at startup.
  Back up: `az webapp ssh` → copy the file, or Kudu (https://$APP.scm.azurewebsites.net) → File manager.
- **Run from package:** `WEBSITE_RUN_FROM_PACKAGE=1` mounts the uploaded zip read-only instead of copying files one by one (a stalled copy on F1 left a half-deployed site that crashed on a missing `libe_sqlite3.so`). The app only writes to `/home/data`.
- **F1 limits:** 60 CPU-minutes/day, no "Always On" → the app sleeps; the 24 h expiry job runs at every start.
  Quota used up → app state `QuotaExceeded`, site 403 until 00:00 UTC (Portal: App Service plan → Quotas).
  A crash loop burns the quota fast: on a startup crash run `az webapp stop` first, fix, then start.
- **Portal Deployment Center** shows "not configured": expected, we deploy with our own `deploy.yml` and a publish
  profile. Don't click *Authorize*/*Save* there; it would add a second workflow to the repo.
- **Mock payment:** without `Stripe__SecretKey` the public site gives free access via the test checkout.
  Set the Stripe test key before sharing the URL.
- **Roll back:** re-run the Deploy workflow of an older green commit, or `git revert` + push.
- **Remove everything:** `az group delete -n $RG`.

## Also before going live
- Login e-mails: Mailtrap sandbox (above). Invoice/reminder mails need n8n: still local, see `docs/architecture.md` (Known limits).
- `Vies:BaseUrl` is already the real VIES endpoint in `appsettings.json` (Development overrides it with the test service).
- If n8n ever moves to a server: docs/n8n.md §6 (`LOOPCASTS_PUBLIC_URL` = the public site, Chat Trigger *Allowed origins*).
