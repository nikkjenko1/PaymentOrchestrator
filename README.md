# Payment Orchestrator

A small payment service that sits between an app and its payment gateways. The app asks for a payment in one simple format, and the orchestrator deals with the gateway, keeps a ledger of what happened, and tells the app when something changes.

It speaks to two gateways:

- **Cybersource**, for payment links. You create a link, send it to the payer, and they pay by card on a hosted page.
- **AllSecure**, for saved cards. A customer registers a card once, and you can charge it later without them being there.

This is a prototype built for university coursework, and **the gateway calls are faked**. Everything around them is real: the ledger, the status handling, the signature checks, the encrypted credentials, the webhooks. But where the code would call Cybersource or AllSecure, it returns a made-up answer instead. No money moves.

The `deploy/` folder installs the whole stack on one Ubuntu 24.04 VM: a .NET 10 API, a Blazor Web UI, PostgreSQL, nginx with HTTPS, and Prometheus with three exporters. One shell script installs each component with apt, configures it and tests it. Two versions start the same script:

- `deploy/vagrant/` makes a VirtualBox VM on your computer.
- `deploy/cloud-init/` configures a new VM at its first boot, for example on Multipass or in a cloud.

## Contents

- [Assignment requirements](#assignment-requirements)
- [Screenshots](#screenshots)
- [Architecture](#architecture)
- [Before you start](#before-you-start)
- [Quick start with Vagrant](#quick-start-with-vagrant)
- [Quick start with cloud-init](#quick-start-with-cloud-init)
- [How the provisioning works](#how-the-provisioning-works)
- [Authentication](#authentication)
- [HTTPS with a local CA](#https-with-a-local-ca)
- [Monitoring](#monitoring)
- [Logging](#logging)
- [Security hardening](#security-hardening)
- [Backups](#backups)
- [Public URL with ngrok](#public-url-with-ngrok)
- [Stop and remove the VM](#stop-and-remove-the-vm)
- [Cheat sheet](#cheat-sheet)
- [Troubleshooting](#troubleshooting)
- [Known limits](#known-limits)
- [How the app works](#how-the-app-works)
- [Run it on your own machine](#run-it-on-your-own-machine)
- [Using the app](#using-the-app)
- [Repository layout](#repository-layout)
- [Possible improvements](#possible-improvements)
- [What this isn't](#what-this-isnt)

## Assignment requirements

| Requirement | How the deploy meets it | Read more |
| --- | --- | --- |
| At least 4 components | nginx, the .NET 10 API, the Blazor Web UI, PostgreSQL 16, Prometheus and three exporters. | [Architecture](#architecture) |
| Install with a package manager | Each component comes from the Ubuntu archive with apt. Only the optional ngrok agent comes from the ngrok apt source. | [Architecture](#architecture) |
| Two versions in separate folders | `deploy/vagrant/` and `deploy/cloud-init/`. Both run the same `deploy/common/provision.sh`, so they cannot drift. | [Provisioning](#how-the-provisioning-works) |
| Authentication and authorization | ASP.NET Core Identity with roles, a Bearer token for API clients, basic auth on `/prometheus/`, and SSH with keys only. | [Authentication](#authentication) |
| Monitoring and logging | Prometheus with seven alert rules, three exporters and three probes. The logs go to a persistent journal. | [Monitoring](#monitoring), [Logging](#logging) |
| Complexity | A full stack on one VM, with HTTPS, monitoring, backups, a sandbox for each app, and an optional public URL. | [Extra features](#extra-features) |
| Speed of deployment | 559 s with Vagrant and 291 s with cloud-init on 2026-11-15, from a new VM to a passed smoke test. | [Deploy time](#deploy-time) |
| Quality | The smoke test checks each step after each run. The run fails if a check fails. | [Provisioning](#how-the-provisioning-works) |
| Ease of use | One command starts the Vagrant version. One `multipass launch` command starts the cloud-init version. A second run deploys a change and keeps the data. | [Vagrant](#quick-start-with-vagrant), [cloud-init](#quick-start-with-cloud-init) |
| Documentation | This README, with the reasons for each design, the known limits, troubleshooting, screenshots and a video of each setup. | [Troubleshooting](#troubleshooting), [Screenshots](#screenshots) |
| Security | ufw, fail2ban, SSH with keys only, the systemd sandbox, no database password, encrypted app keys and a login rate limit. | [Security hardening](#security-hardening) |
| Valid HTTPS certificates | The local CA gives a valid certificate on each computer that imports `rootCA.pem`. The ngrok URL has a publicly valid certificate, but TLS ends at ngrok. Let's Encrypt needs a domain, which the project does not have. | [HTTPS](#https-with-a-local-ca), [ngrok](#public-url-with-ngrok) |
| Performance | HTTP/2, a TLS session cache, and an alert on slow responses. No load test was run. | [Alerts](#alerts) |
| Best practices | Idempotent steps, secrets made on the VM and never in git, a pinned tag for the cloud-init clone, least privilege for each service user, and daily backups with a restore drill. | [Backups](#backups) |

### Extra features

- **Smoke test.** Each provisioning run ends with one check for each step. A failed check fails the run.
- **Restore drill.** Each smoke test makes a database dump and restores it into a scratch database.
- **Idempotent redeploy.** A second run keeps the secrets, the CA and the database.
- **systemd sandbox.** `systemd-analyze security` gives 1.2 for the API and 1.1 for the Web UI, down from 5.4 and 5.2.
- **No database password.** PostgreSQL has no TCP port. The apps log in with peer auth.
- **Encrypted app keys.** A certificate made on the VM encrypts the keys that protect the stored gateway credentials.
- **Daily backups** as a read-only user, with 7 days of retention.
- **Alerts** with a runbook table, including a latency alert and a 99 % availability SLO.
- **Public URL.** The optional ngrok agent gives the VM a public HTTPS URL.
- **Gateway docs check.** **Help > Gateway docs** makes the API call the AllSecure and Cybersource documentation, and shows the status and time of each. On the VM, it proves that the API can reach the internet.
- **Monitoring page.** **Admin > Monitoring** shows each scrape target, its probe result and the active alerts.

### Deploy time

From a new VM to a passed smoke test, in the tests on 2026-11-15: 559 s with `vagrant up`, and 291 s with cloud-init on Multipass. Most of the time goes to the .NET SDK install and the app build.

## Screenshots

Two videos show the deploys:

- [Vagrant setup](docs/videos/vagrant.mp4) shows `vagrant up` with the smoke test, the CA import and the login, then a walk through the app: the dashboard, the Monitoring page, the user guide, a new user and a gateway account.
- [Cloud-init setup](docs/videos/cloud-init-setup.mp4) shows the whole cloud-init quick start: the launch, the result check, the CA import and the first login. The wait for cloud-init is sped up, and the admin password is hidden.

The login page, with HTTPS from the local CA of the VM:

![The login page](docs/screenshots/01-login.png)

The dashboard after the login:

![The dashboard after the login](docs/screenshots/02-dashboard.png)

The Prometheus targets:

![The Prometheus targets](docs/screenshots/03-prometheus-targets.png)

The Prometheus alerts. The screenshot is from the time of the first five alert rules:

![The Prometheus alerts](docs/screenshots/04-prometheus-alerts.png)

`/api/coffee` through nginx, with the local CA:

![/api/coffee returns 418](docs/screenshots/05-api-coffee.png)

The smoke test. The screenshot is from an earlier version of the checks:

![The smoke test](docs/screenshots/06-smoke-test.png)

## Architecture

```
  Browser or API client (trusts rootCA.pem)
        |
        |  HTTPS on port 443. Port 80 only sends a 301 to HTTPS.
        v
 +----------------------------------- Ubuntu 24.04 VM -----------------------------------+
 |                                                                                        |
 |  nginx --+-- /api/ ----------------------> API (.NET 10)          127.0.0.1:5000       |
 |          +-- / and /_blazor -------------> Web UI (Blazor Server) 127.0.0.1:5001       |
 |          +-- /prometheus/ (basic auth) ---> Prometheus             127.0.0.1:9090       |
 |                                                                                        |
 |  Web UI ----- HTTP -----------------------> API                                        |
 |  API -------- Unix socket, peer auth -----> PostgreSQL 16 (no TCP)                     |
 |  API -------- HTTP, Admin > Monitoring ---> Prometheus                                 |
 |  Prometheus - scrape every 15 s ----------> node exporter      127.0.0.1:9100          |
 |                                             postgres exporter  127.0.0.1:9187          |
 |                                             blackbox exporter  127.0.0.1:9115          |
 |  Backup timer, daily at 02:00 -- pg_dump -> /var/backups/payment-orchestrator          |
 |                                                                                        |
 +----------------------------------------------------------------------------------------+
```

| Component | Package | Listens on | Runs as |
| --- | --- | --- | --- |
| nginx 1.24 | `nginx` | `0.0.0.0:80`, `0.0.0.0:443` | `root` (master), `www-data` (workers) |
| API (.NET 10) | `dotnet-sdk-10.0` | `127.0.0.1:5000` | `payment-api` |
| Web UI (Blazor Server) | `dotnet-sdk-10.0` | `127.0.0.1:5001` | `payment-web` |
| PostgreSQL 16 | `postgresql` | Unix socket `/var/run/postgresql` only | `postgres` |
| Prometheus 2.45 | `prometheus` | `127.0.0.1:9090` | `prometheus` |
| node exporter 1.7 | `prometheus-node-exporter` | `127.0.0.1:9100` | `prometheus` |
| postgres exporter 0.15 | `prometheus-postgres-exporter` | `127.0.0.1:9187` | `prometheus` |
| blackbox exporter 0.24 | `prometheus-blackbox-exporter` | `127.0.0.1:9115` | `prometheus` |
| OpenSSH | `openssh-server` | port 22 | `root` |
| ngrok agent (optional) | `ngrok` | no port, it connects out to ngrok | a dynamic user `ngrok` |

All packages come from the Ubuntu archive with apt, except the optional ngrok agent. The VM needs internet access to download the packages. The firewall lets in only the ports 22, 80 and 443.

## Before you start

| Version | Tools |
| --- | --- |
| Vagrant | VirtualBox 7 and Vagrant 2.4 or newer |
| cloud-init | Multipass |

Both versions also need git. Install commands:

- **Windows:** run `winget install <ID>` once for each ID: `Oracle.VirtualBox`, `Hashicorp.Vagrant`, `Canonical.Multipass` and `Git.Git`. Restart the computer after the install.
- **macOS:** `brew install --cask virtualbox vagrant multipass`. `xcode-select --install` gives git.
- **Ubuntu:** `sudo snap install multipass`, `sudo apt install git virtualbox`, and Vagrant from the [HashiCorp apt repository](https://developer.hashicorp.com/vagrant/install), because the Ubuntu archive can have an old version.

Check the computer:

1. Turn on the CPU virtualization (Intel VT-x or AMD-V) in the BIOS or UEFI settings.
2. Keep 4 GB of RAM and 15 GB of disk free for the VM.
3. On Windows, Multipass uses Hyper-V, which needs Windows 10 or 11 Pro, Enterprise or Education. On Windows Home, run `multipass set local.driver=virtualbox` after you install VirtualBox.

Each of these commands must show a version: `vagrant --version` and `multipass version`.

Clone the repository:

```bash
git clone https://github.com/devops-fri-26/sk-23-virtualization.git
cd sk-23-virtualization
```

Git asks you to log in to GitHub the first time.

## Quick start with Vagrant

The video [Vagrant setup](docs/videos/vagrant.mp4) shows these steps.

The VM gets 2 vCPUs, 4 GB of RAM, the IP address `192.168.56.10` and the hostname `payment-orchestrator`.

1. Start the VM. Run this in the repository root:

   ```bash
   cd deploy/vagrant
   vagrant up
   ```

   The output ends with `Smoke test passed.` Each later `vagrant` command runs in `deploy/vagrant`. The [Vagrant cheat sheet](#vagrant) has the admin password and the other commands.

2. Trust the local CA. After the provisioning, the Vagrantfile copies the CA file to `deploy/vagrant/.ca/rootCA.pem`. On Windows, in PowerShell:

   ```powershell
   Import-Certificate -FilePath .ca\rootCA.pem -CertStoreLocation Cert:\CurrentUser\Root
   ```

   On macOS:

   ```bash
   sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain .ca/rootCA.pem
   ```

   On Linux:

   ```bash
   sudo cp .ca/rootCA.pem /usr/local/share/ca-certificates/payment-orchestrator-ca.crt
   sudo update-ca-certificates
   ```

   Firefox, and Chrome on Linux, have their own store. In Firefox, open **Settings**, **Privacy & Security**, **View Certificates**, **Authorities**, click **Import**, choose the file, and tick **Trust this CA to identify websites**.

3. Get the admin password. The user name is `admin`:

   ```bash
   vagrant ssh -c "sudo cat /root/payment-orchestrator-credentials"
   ```

4. Open `https://192.168.56.10` and log in. Prometheus is at `https://192.168.56.10/prometheus/`. Its password is in [Monitoring](#monitoring).

To deploy a change again, run `vagrant provision`. Each step is idempotent, so a second run keeps the secrets, the CA and the database. To stop the VM, run `vagrant halt`.

## Quick start with cloud-init

You need Multipass and your own GitHub token. The VM clones the repository with the token at the first boot. Vagrant needs no token, because it uses your local checkout.

### Make your GitHub token

The usual way to let a server clone a private repository is a read-only deploy key in the settings of the repository. We have no access to those settings in the organization, so we could not set one up. A personal token with read-only access is the way that is left.

Each person who deploys makes their own token. Do not share a token, and do not commit it.

1. On GitHub, open **Settings**, **Developer settings**, **Personal access tokens**, **Fine-grained tokens**, then click **Generate new token**.
2. Set **Resource owner** to `devops-fri-26`.
3. Set **Expiration** to a date shortly after you need the deploy.
4. Under **Repository access**, choose **Only select repositories**, then `sk-23-virtualization`.
5. Under **Repository permissions**, set **Contents** to **Read-only**.
6. Click **Generate token**, and copy the token.

### Start the VM

The video [Cloud-init setup](docs/videos/cloud-init-setup.mp4) shows these steps.

`deploy/cloud-init/user-data.yaml` holds the placeholder `GITHUB_TOKEN`, not a real token. The launch puts your token in its place and starts the VM with it. The token isn't saved on your computer.

On Windows, run this in PowerShell in the repository root. It asks for the token without showing it:

```powershell
$token = [System.Net.NetworkCredential]::new('', (Read-Host "GitHub token" -AsSecureString)).Password
(Get-Content -Raw deploy/cloud-init/user-data.yaml).Replace('GITHUB_TOKEN', $token) | multipass launch 24.04 --name payment-orchestrator --cpus 2 --memory 4G --disk 15G --timeout 1800 --cloud-init -
Remove-Variable token
```

On macOS and Linux, run this in bash in the repository root:

```bash
read -rsp "GitHub token: " token; echo
sed "s/GITHUB_TOKEN/$token/" deploy/cloud-init/user-data.yaml | multipass launch 24.04 --name payment-orchestrator --cpus 2 --memory 4G --disk 15G --timeout 1800 --cloud-init -
unset token
```

For a cloud provider, paste the content of `user-data.yaml` into its user data field, with your token in place of `GITHUB_TOKEN`.

The launch waits until cloud-init ends, for up to 30 minutes, and then shows `Launched: payment-orchestrator`. Then:

1. Check the result:

   ```bash
   multipass exec payment-orchestrator -- cloud-init status
   ```

   `status: done` means that the deploy and the smoke test passed. `status: error` means that a step or a check failed. See [Troubleshooting](#troubleshooting). The [cloud-init cheat sheet](#cloud-init) has the admin password and the other commands.

2. Get the admin password. The user name is `admin`:

   ```bash
   multipass exec payment-orchestrator -- sudo cat /root/payment-orchestrator-credentials
   ```

3. Copy the CA file to the current folder, and trust it. On Windows, in PowerShell:

   ```powershell
   multipass exec payment-orchestrator -- cat /etc/payment-orchestrator/ca/rootCA.pem | Set-Content -Encoding ascii rootCA.pem
   Import-Certificate -FilePath rootCA.pem -CertStoreLocation Cert:\CurrentUser\Root
   ```

   Edge and Chrome then trust the VM. Firefox has its own certificate list: open **Settings**, **Privacy & Security**, **View Certificates**, **Authorities**, click **Import**, choose `rootCA.pem`, and tick **Trust this CA to identify websites**. To remove it later, select the `mkcert` entry in the same list and click **Delete or Distrust**.

   On macOS and Linux, use the commands of step 2 of the Vagrant quick start, with `rootCA.pem` in place of `.ca/rootCA.pem`.

4. Open `https://payment-orchestrator.mshome.net` on Windows, or `https://<VM address>` on other hosts. `multipass info payment-orchestrator` shows the address.

The VM always runs a tagged version, never the newest `main`, so a half-finished change never reaches a VM. To deploy a change, push it with a new tag, for example `v1.2`, and change the tag in `user-data.yaml` for new VMs. Then open a shell on the VM with `multipass shell payment-orchestrator` and run this. It asks for the tag and your token:

```bash
sudo bash -c 'set -e; read -rp "Tag: " tag; read -rsp "GitHub token: " t; echo; cd /usr/local/src/payment-orchestrator; git fetch --depth 1 "https://oauth2:$t@github.com/devops-fri-26/sk-23-virtualization.git" tag "$tag"; git checkout --detach "$tag"; bash deploy/common/provision.sh /usr/local/src/payment-orchestrator'
```

> [!WARNING]
> The token stays on the VM. It can only read this one repository, and it expires. Revoke it on GitHub when you no longer need the deploy.

### How user-data.yaml works

cloud-init sets up the machine with its native modules. The shared scripts install, configure and test the app stack, so the two versions cannot drift. `user-data.yaml` has these parts:

1. `hostname`, `timezone`, `ssh_pwauth: false` and `disable_root: true` set the machine and SSH.
2. `users` makes the system users `payment-api`, `payment-web` and `payment-backup`, and keeps the normal `ubuntu` user.
3. `packages` installs most of the apt packages in one run. The steps install nginx and Prometheus later, after the firewall is on.
4. `runcmd` has one script that stops at the first error:
   1. `git clone --depth 1 --branch v1.1` gets the tag `v1.1` into `/usr/local/src/payment-orchestrator`, with your token.
   2. `git remote set-url` removes the token from the git settings of the clone.
   3. `bash deploy/common/provision.sh` runs with that directory as the source directory.
5. `final_message` writes the time since the boot to the log.

cloud-init runs these modules in this order on the first boot:

| Stage | Module | What it does here |
| --- | --- | --- |
| init | `set_hostname`, `users_groups`, `ssh`, `set_passwords` | Sets the hostname, makes the users, and applies the root login and password login settings. |
| config | `timezone` | Sets the time zone. |
| config | `runcmd` | Writes the script into a file. It does not run it. |
| final | `package_update_upgrade_install` | Updates the apt lists once and installs `packages`. It is the first module of the stage. |
| final | `scripts_user` | Runs the `runcmd` script, after the package install, so `git` is installed. |
| final | `final_message` | Writes the message with the time since the boot. |

So the `runcmd` commands run after all packages are installed. The file has no `write_files` entry, because that module runs early, before the packages exist. The provisioning steps install each config file instead.

On Windows, open the VM by its name, `https://payment-orchestrator.mshome.net`, and keep `--name payment-orchestrator` in the launch command.

| | Vagrant | cloud-init |
| --- | --- | --- |
| Source directory | `/vagrant`, the synced folder | `/usr/local/src/payment-orchestrator`, a git clone of the tag in `user-data.yaml` |
| Who starts `provision.sh` | Vagrant, over SSH, after the boot | cloud-init, in the guest, at the end of the first boot |
| Deploy again | `vagrant provision`, with the files of your checkout | `git fetch` and `git checkout` of a tag, then `provision.sh` |

## How the provisioning works

`deploy/common/provision.sh` takes the source directory as its argument. It runs each `deploy/common/steps/*.sh` in name order, then `deploy/common/smoke-test.sh`. If a step fails, the run stops with a non-zero exit code.

| Step | What it does |
| --- | --- |
| `10-base.sh` | Installs the base tools. Creates the system users `payment-api` and `payment-web`. |
| `15-firewall.sh` | Turns on ufw before a service opens a port. |
| `20-postgresql.sh` | Installs PostgreSQL. Creates the role `payment-api` and its database. Turns off TCP. |
| `30-app.sh` | Installs the .NET SDK. Makes the secrets once. Builds the API and the Web UI, and installs their systemd units. |
| `40-nginx-tls.sh` | Installs nginx and mkcert. Makes the local CA once and a new server cert on each run. Installs the nginx site. |
| `50-monitoring.sh` | Installs Prometheus and the three exporters, the `/prometheus/` location and the journald limits. |
| `60-hardening.sh` | Adds the sshd settings, fail2ban, unattended-upgrades and the systemd sandbox of the apps. |
| `70-backups.sh` | Installs the daily database backup. |
| `80-ngrok.sh` | Only if the VM has an ngrok token file: installs the ngrok agent. |

`smoke-test.sh` runs each `deploy/common/checks/*.sh`, shows all failures, and then fails if one check failed. The checks prove these facts, among others:

- ufw allows only 22, 80 and 443 over TCP.
- PostgreSQL has no network port, and the API logs in without a password.
- Through nginx, the admin can log in to the API and to the Web UI.
- HTTPS works for each address, old TLS versions are refused, and the security headers are there.
- Each Prometheus target is up, and `/prometheus/` returns 401 with no password.
- sshd refuses passwords and root, and the apps run with their sandbox.
- A new dump restores into a scratch database with the same row counts.

## Authentication

- The API uses ASP.NET Core Identity. The Web UI sends each login to the API and keeps the result in a cookie. Step 30 makes a random password for the bootstrap admin `admin` and writes it to `/root/payment-orchestrator-credentials`, which only root can read.
- An API client logs in at `/api/identity/login` and sends the token as a Bearer token.
- nginx and the Web UI limit the login to about 10 tries per minute for each address, and 5 failed logins lock the account for some minutes.
- `/prometheus/` needs a password, because Prometheus has no login of its own. The user name is `prometheus`, and the random password is in `/root/prometheus-credentials`.
- SSH accepts only keys.

## HTTPS with a local CA

> [!WARNING]
> The HTTPS certificate is not publicly valid. A local CA on the VM signs it. Only a computer that imports `rootCA.pem` trusts it.

There is no domain, so step 40 makes a local CA with `mkcert`.

- mkcert makes the CA once, and its private key stays on the VM.
- Each run makes a new server certificate for the name and the IP addresses of the VM.
- nginx allows only current TLS versions and adds the usual security headers.
- `vagrant destroy` deletes the CA. The next VM makes a new one, which you must import again.

## Monitoring

Prometheus pulls the metrics of each target every 15 s. The exporters can only be reached from inside the VM. nginx publishes Prometheus at `https://<VM address>/prometheus/` with basic auth.

| Job | Target | What it shows |
| --- | --- | --- |
| `prometheus` | `127.0.0.1:9090` | Prometheus itself |
| `node` | `127.0.0.1:9100` | CPU, RAM, disk and network of the VM |
| `postgres` | `127.0.0.1:9187` | The statistics of PostgreSQL |
| `blackbox` | `http://127.0.0.1:5000/ready` | The API and its database connection |
| `blackbox` | `http://127.0.0.1:5001/login` | The Web UI |
| `blackbox` | `https://127.0.0.1/login` | nginx, TLS and the Web UI, as a user sees them |

The user name is `prometheus`. To see the password, run `vagrant ssh -c "sudo cat /root/prometheus-credentials"`, or on the cloud-init VM `multipass exec payment-orchestrator -- sudo cat /root/prometheus-credentials`. The pages are `/prometheus/classic/targets` and `/prometheus/classic/alerts`.

### Alerts

Each alert rule has a `runbook` annotation that points to this table.

| Alert | Fires when | What to do |
| --- | --- | --- |
| `TargetDown` | A target does not answer for 2 minutes. | Run `systemctl status <service>` and `journalctl -u <service>` for the service of that job. |
| `AppNotReady` | A blackbox probe fails for 2 minutes. | Read `journalctl -u payment-api` or `journalctl -u payment-web`. If `/ready` fails, check PostgreSQL. |
| `PostgresDown` | The exporter cannot connect to PostgreSQL for 1 minute. | Run `systemctl status postgresql@16-main` and read its journal. |
| `DiskAlmostFull` | Less than 10 % of `/` is free for 5 minutes. | Run `sudo du -sh /var/backups/payment-orchestrator /var/log/journal`, and remove old files with `sudo`. |
| `CertExpiresSoon` | The cert expires in less than 14 days. | Provision again. `40-nginx-tls.sh` makes a new cert on each run. |
| `SlowResponse` | A probe needs more than 1 s for 5 minutes. | Check the CPU and the RAM in the node exporter metrics, and read the app journal. |
| `AvailabilityBelowSlo` | Less than 99 % of the probes of one target succeed in 7 days. | Find the cause of the down time in the journal. |

The availability goal (SLO) is 99 % of successful probes per target in 7 days, which is about 1 hour and 40 minutes of down time per week.

The VM has no Alertmanager, so nobody gets an alert message. The alerts show on the Alerts page of Prometheus and on **Admin > Monitoring**.

## Logging

The API and the Web UI write their logs to stdout, and systemd sends them to journald. The journal is kept on disk, so the logs stay after a reboot, and it is limited to 500 MB.

| Command | Shows |
| --- | --- |
| `journalctl -u payment-api -f` | The API log, live |
| `journalctl -u payment-web --since "1 hour ago"` | The Web UI log of the last hour |
| `journalctl -p err -b` | Each error of the current boot |

nginx writes `/var/log/nginx/access.log` and `error.log`. PostgreSQL writes `/var/log/postgresql/postgresql-16-main.log`. logrotate rotates these files.

## Security hardening

- **Firewall.** ufw denies each incoming connection except the ports 22, 80 and 443. Step 15 turns it on before a service opens a port.
- **SSH.** SSH accepts keys only, and root cannot log in.
- **fail2ban.** After 5 failed SSH logins in 10 minutes, it bans the address for 10 minutes.
- **Security updates.** unattended-upgrades installs the security updates each day. The Vagrant box is the exception, see [Known limits](#known-limits).
- **Service users.** Each app runs as its own system user, with no login shell.
- **systemd sandbox.** systemd limits what each app can read, write and call. If an attacker takes over an app, the damage stays small.
- **Database.** PostgreSQL has no network port, and the apps log in without a password.
- **Encrypted keys.** The API encrypts its keys with a certificate that the VM makes, so a database dump alone cannot reveal the gateway credentials.

## Backups

A systemd timer starts the backup each day at 02:00.

- The backup runs `pg_dump` as its own user, with read-only access to the database.
- The dumps go to `/var/backups/payment-orchestrator`. The backup keeps 7 days of dumps.
- Each smoke test makes a dump and restores it into a scratch database.

```bash
systemctl list-timers payment-orchestrator-backup.timer
sudo ls -l /var/backups/payment-orchestrator
sudo systemctl start payment-orchestrator-backup.service
```

> [!WARNING]
> A dump alone can't restore the stored gateway credentials. Copy `/etc/payment-orchestrator/dataprotection.pfx` and `api.env` off the VM once, and keep them apart from the dumps.

<details>
<summary>Restore a dump on the same VM</summary>

`dropdb` deletes the live database. First make a dump of the current state with `sudo systemctl start payment-orchestrator-backup.service`, then choose a dump from before the error:

```bash
sudo systemctl stop payment-web.service payment-api.service
sudo -u postgres dropdb payment_orchestrator
sudo -u postgres createdb --owner=payment-api payment_orchestrator
sudo sh -c 'runuser -u postgres -- pg_restore --exit-on-error -d payment_orchestrator < /var/backups/payment-orchestrator/<dump file>'
sudo systemctl start payment-api.service payment-web.service
```

</details>

## Public URL with ngrok

The VM has no public address. If the VM has an ngrok token file, step 80 installs the ngrok agent and runs it as a systemd service. No port opens on the VM.

> [!CAUTION]
> With the token file, anyone on the internet can open the Web UI, the API and `/prometheus/` (with basic auth). ngrok can read the requests.

To turn it on, get the authtoken from the ngrok dashboard, open a shell on the VM (`vagrant ssh` or `multipass shell payment-orchestrator`), and run this. It does not show the token:

```bash
sudo bash -c 'umask 077; read -rsp "ngrok authtoken: " t; echo; echo "Read ${#t} characters."; printf "NGROK_AUTHTOKEN=%s\n" "$t" > /etc/payment-orchestrator/ngrok.env'
```

To use the fixed dev domain of your account in place of a random URL, add it after the token line. Add it again after you set a new token:

```bash
echo 'NGROK_URL=https://<your dev domain>' | sudo tee -a /etc/payment-orchestrator/ngrok.env >/dev/null
```

Then provision again. To see the public URL, run `journalctl -u ngrok -o cat | grep -o 'url=https://[^ ]*' | tail -n 1` on the VM. To turn it off, delete `/etc/payment-orchestrator/ngrok.env` and provision again.

## Stop and remove the VM

| Task | Vagrant (in `deploy/vagrant`) | cloud-init |
| --- | --- | --- |
| Stop the VM | `vagrant halt` | `multipass stop payment-orchestrator` |
| Start it again | `vagrant up` | `multipass start payment-orchestrator` |
| Delete the VM | `vagrant destroy -f` | `multipass delete --purge payment-orchestrator` |
| Delete the downloaded image | `vagrant box remove bento/ubuntu-24.04` | Multipass manages its image cache by itself. |

Do not use `vagrant suspend`. Use `vagrant halt`.

After you delete the VM, remove its CA from your computer, because the next VM makes a new CA. On Windows, list the CA entries, then remove them.

```powershell
Get-ChildItem Cert:\CurrentUser\Root | Where-Object Subject -like "*mkcert*" | Select-Object Subject, NotAfter
Get-ChildItem Cert:\CurrentUser\Root | Where-Object Subject -like "*mkcert*" | Remove-Item
```

On macOS, delete the `mkcert` entry in **Keychain Access**, **System**. On Linux, delete the file from `/usr/local/share/ca-certificates/` and run `sudo update-ca-certificates --fresh`.

## Cheat sheet

### Addresses and logins

The VM address is `192.168.56.10` for Vagrant, and `payment-orchestrator.mshome.net` for cloud-init on Windows.

| What | Address | User name | Password |
| --- | --- | --- | --- |
| Web UI | `https://<VM address>/` | `admin` | in `/root/payment-orchestrator-credentials` |
| API | `https://<VM address>/api/` | `admin`, through `/api/identity/login` | the same admin password |
| Monitoring page of the Web UI | **Admin > Monitoring** | `admin` | the same admin password |
| Prometheus | `https://<VM address>/prometheus/` | `prometheus` | in `/root/prometheus-credentials` |
| Prometheus targets | `https://<VM address>/prometheus/classic/targets` | `prometheus` | the same Prometheus password |
| Prometheus alerts | `https://<VM address>/prometheus/classic/alerts` | `prometheus` | the same Prometheus password |

The admin and the Prometheus logins are separate. If the browser keeps rejecting the Prometheus login, close the tab and open a new one.

### Vagrant

Run each command in `deploy/vagrant`.

| Task | Command |
| --- | --- |
| See the state of the VM | `vagrant status` |
| Start the VM, or create it the first time | `vagrant up` |
| Deploy again, or repair a failed run | `vagrant provision` |
| Run only the checks | `vagrant ssh -c "sudo bash /vagrant/deploy/common/smoke-test.sh"` |
| Get the admin password | `vagrant ssh -c "sudo cat /root/payment-orchestrator-credentials"` |
| Get the Prometheus password | `vagrant ssh -c "sudo cat /root/prometheus-credentials"` |
| Open a shell on the VM | `vagrant ssh` |
| Read the API log | `vagrant ssh -c "journalctl -u payment-api -n 50"` |
| Read the Web UI log | `vagrant ssh -c "journalctl -u payment-web -n 50"` |
| See the state of the services | `vagrant ssh -c "systemctl is-active payment-api payment-web nginx postgresql@16-main prometheus"` |
| Make a database backup now | `vagrant ssh -c "sudo systemctl start payment-orchestrator-backup.service"` |
| List the backups | `vagrant ssh -c "sudo ls -l /var/backups/payment-orchestrator"` |
| Stop the VM | `vagrant halt` |
| Delete the VM | `vagrant destroy -f` |

If `vagrant up` stops at a step, for example after a network loss, fix the cause and run `vagrant provision`. Each step skips what is already done. If it fails again, delete the VM and run `vagrant up`.

### cloud-init

| Task | Command |
| --- | --- |
| See the VMs | `multipass list` |
| See the result of the first boot | `multipass exec payment-orchestrator -- cloud-init status` |
| Find the first error | `multipass exec payment-orchestrator -- grep -n -m 5 -iE "fatal\|error\|failed" /var/log/cloud-init-output.log` |
| Get the admin password | `multipass exec payment-orchestrator -- sudo cat /root/payment-orchestrator-credentials` |
| Get the Prometheus password | `multipass exec payment-orchestrator -- sudo cat /root/prometheus-credentials` |
| See the IP address | `multipass info payment-orchestrator` |
| Get the CA file (PowerShell) | `multipass exec payment-orchestrator -- cat /etc/payment-orchestrator/ca/rootCA.pem \| Set-Content -Encoding ascii rootCA.pem` |
| Open a shell on the VM | `multipass shell payment-orchestrator` |
| Run only the checks | `multipass exec payment-orchestrator -- sudo bash /usr/local/src/payment-orchestrator/deploy/common/smoke-test.sh` |
| Read the API log | `multipass exec payment-orchestrator -- journalctl -u payment-api -n 50` |
| Read the Web UI log | `multipass exec payment-orchestrator -- journalctl -u payment-web -n 50` |
| See the state of the services | `multipass exec payment-orchestrator -- systemctl is-active payment-api payment-web nginx postgresql@16-main prometheus` |
| Make a database backup now | `multipass exec payment-orchestrator -- sudo systemctl start payment-orchestrator-backup.service` |
| List the backups | `multipass exec payment-orchestrator -- sudo ls -l /var/backups/payment-orchestrator` |
| Deploy a new tag | See the redeploy command in [Start the VM](#start-the-vm). |
| Stop or start the VM | `multipass stop payment-orchestrator`, `multipass start payment-orchestrator` |
| Delete the VM | `multipass delete --purge payment-orchestrator` |

The status of the first boot tells you what to do:

- `done`: the deploy and the smoke test passed.
- `running`: cloud-init still works. Wait, and check again.
- `error`: a step failed, for example after a network loss. Delete the VM and run the launch command again.

## Troubleshooting

| Problem | Cause and fix |
| --- | --- |
| The cloud-init clone fails with `Authentication failed` or `Repository not found` | The token is wrong, expired or still pending. Delete the VM, make a [new token](#make-your-github-token), and run the launch command again. |
| `cloud-init status --long` shows `error` | Read `/var/log/cloud-init-output.log` on the VM. The first error line names the failed step or check. |
| `vagrant up` stops at a step | The output names the step or the check. Fix the cause, then run `vagrant provision`. |
| `vagrant up` hangs at the boot | Run `vagrant halt --force`, then `vagrant up`. |
| The browser shows a cert error | Import `rootCA.pem` again after a new VM. After an address change, open the VM by its name, or provision again. |
| `.ca/rootCA.pem` is missing after a failed `vagrant up` | The file appears only after a passed run. Read it with `vagrant ssh -c "sudo cat /etc/payment-orchestrator/ca/rootCA.pem"`. |
| The login fails | Read the admin password again from `/root/payment-orchestrator-credentials`. After 5 failed logins, the account is locked for some minutes. |
| An app does not start | Run `systemctl status payment-api` and `journalctl -u payment-api -b`. The same works for `payment-web`. |

## Known limits

- The certificate is not publicly valid. See [HTTPS with a local CA](#https-with-a-local-ca).
- The alerts go nowhere. They show only in Prometheus and on **Admin > Monitoring**.
- The Vagrant VM installs no updates by itself. Run `vagrant ssh -c "sudo apt-get update && sudo unattended-upgrade -v"`.
- The dumps stay on the VM disk. The VM can lose the data of up to one day.
- The gateway calls return fixed answers.

## How the app works

A few ideas hold the whole thing together.

**Every operation is a transaction in the ledger.** A payment, a refund, a card registration, a void, a card removal: each is one row with a status. The status is one of `Pending`, `RedirectRequired` (waiting for the payer to do something), `Succeeded`, `Declined` or `Failed`. Each change of status is also recorded as an event, so you can see the history and not only where things ended up.

**An unclear answer is never treated as a "no".** If the gateway times out or says something the service doesn't understand, the transaction stays as it was until someone asks again. Guessing wrong in either direction costs somebody money.

**The same card charge can't go through twice.** A second AllSecure charge with the same merchant reference is refused while the first is still open or has succeeded. Refunds are checked against what's left of the payment, and two refunds racing each other can't both win.

**Gateway credentials are encrypted at rest.** They're protected with ASP.NET Core Data Protection before they reach the database, and the API never hands them back out, not even to admins. Customer details kept with a saved card get the same treatment. The full card number is never stored at all, only the brand, the last four digits and the expiry date.

**Callbacks have to prove where they came from.** AllSecure reports results by calling back. The service checks the signature on each call against the account's shared secret and rejects anything that doesn't match. That route is also rate limited per client address.

**Your app hears about changes through webhooks.** If you configure a URL and a secret, every status change is posted there with a signature, so your app can check that it came from the orchestrator. A failed delivery is retried for up to three days.

**A backend can skip the login.** Besides user tokens, the API accepts a fixed key in the `X-Api-Key` header, meant for a server that calls the orchestrator on behalf of one user.

### Inside the API

The API is one ASP.NET Core project, `PaymentOrchestrator/`, built as a minimal API on .NET 10. There are no controllers. It's small enough that you can follow a request from start to finish:

```
request ─▶ ApiEndpoints.cs ─▶ CybersourceGateway / AllSecureGateway ─▶ AppDbContext ─▶ PostgreSQL
            (route, auth,       (build the gateway call, read the       (save the
             validation)         answer, decide the new status)          transaction)
```

- **`Program.cs`** wires everything up: the database, Identity, Data Protection, rate limiting, health checks and the background jobs. It's split into marked sections, so it reads top to bottom.
- **`ApiEndpoints.cs`** holds the routes, grouped by area. Each one has a short summary and description, which is also what you see in the Scalar docs.
- **`Services/`** holds the work: one class per gateway, the webhook signing, the key encryption, the gateway docs check and the monitoring page's call to Prometheus.
- **`Database/`** holds the entity classes, the `AppDbContext` and the migrations.

**Logging in.** `POST /api/identity/login` checks the user name and password and returns an access token with an expiry time. The other routes under `/api/` then need that token as a Bearer token, or the backend key in `X-Api-Key`. Only the login, the AllSecure callback (which checks its own signature), a Cybersource health route and `/api/coffee` are open. Routes under `/api/admin/` also need the `Admin` role. There are two roles, `User` and `Admin`. Outside development mode, a password needs at least 12 characters, with an upper case letter, a lower case letter, a digit and a symbol.

**When it starts,** the API applies any database migration that hasn't run yet and creates the two roles and the first admin. There's no separate setup command.

**In the background,** a timer runs every 30 seconds. It sends the webhooks that are due and the AllSecure voids that are still waiting. A failure is logged, and the next round tries again.

**Protecting itself.** The AllSecure callback route has a rate limit per client address, and errors never show a stack trace.

**For monitoring,** `/health` says the process is up, `/ready` also checks that the database answers, and `/version` shows the build.

The main libraries are Entity Framework Core with the Npgsql provider, ASP.NET Core Identity, and Scalar for the API docs page.

**No response caching.** Every call reads the database fresh. A cached payment status could be out of date, and in a payment app that's wrong data.

### Inside the dashboard

The dashboard, `PaymentOrchestrator.Web/`, is a Blazor Web App with interactive server rendering. The pages run on the server, and the browser keeps a live connection to it. The components come from MudBlazor. The CSS, JavaScript and images get versioned file names, so the browser caches them and only downloads them again after a change.

It has no database and no business logic. Everything goes through one class, **`PaymentApi.cs`**, a typed `HttpClient` that calls the API. The request and response types come from `PaymentOrchestrator.Contracts/`, the same project the API uses, so the two can't drift apart.

**Logging in** works like this:

1. The login page sends the user name and password to the API, and gets an access token back.
2. It asks the API who that user is and which roles they have.
3. It stores the token and the roles in an encrypted cookie, which expires when the token does.
4. Every later call to the API sends that token as a Bearer token.

So the dashboard never decides on its own what a user may do. The API checks the token on every call, and the dashboard only hides the menu items that wouldn't work anyway. The login form is limited to 10 attempts a minute per address, and logging out is a form post with an antiforgery check.

| Menu | Page | What it does |
| --- | --- | --- |
| Dashboard | `/` | Totals and the latest transactions |
| Cybersource | `/cybersource/payment-links` | Create payment links, refresh them, refund them |
| Cybersource | `/cybersource/refunds` | The refunds |
| Account | `/gateway-accounts` | Your own gateway accounts |
| Admin | `/admin/users` | Create users |
| Admin | `/admin/gateway-accounts` | Store gateway credentials for any user |
| Admin | `/admin/monitoring` | The monitored parts and the active alerts, from Prometheus |
| Help | `/gateway-docs` | Checks that both gateways' docs pages answer |
| Help | `/help/user-guide.pdf` | The user guide |

### The database

The data lives in one PostgreSQL database, and only the API connects to it. The schema comes from Entity Framework Core migrations in `PaymentOrchestrator/Database/Migrations/`, which the API applies when it starts. The app's own tables and all columns are written in `snake_case`.

```mermaid
erDiagram
    gateway_accounts ||--o{ transactions : "has"
    transactions ||--o{ transaction_events : "status history"
    transactions ||--o{ transactions : "refund of"
    gateway_accounts ||--o{ saved_cards : "has"
```

In words:

- A user has one **gateway account** for each gateway and mode (sandbox or production).
- Each account has many **transactions**. A refund is also a transaction, and it points to the payment it refunds.
- Each transaction has many **events**, one for each change of its status.
- An AllSecure account can have many **saved cards**.

| Table | What it holds |
| --- | --- |
| `gateway_accounts` | One gateway login per user, gateway and mode (sandbox or production). The credentials are encrypted. |
| `transactions` | The ledger: one row per operation, with its status, amount, currency, merchant reference and the gateway's IDs. |
| `transaction_events` | Every status change of a transaction, with the gateway's answer and the webhook delivery state. |
| `saved_cards` | Cards saved with AllSecure: the gateway token, brand, last four digits and expiry. Customer details are encrypted. |
| `data_protection_keys` | The keys that encrypt the credentials. They can be encrypted themselves with a certificate. |
| `AspNetUsers`, `AspNetRoles` and the other `AspNet*` tables | The users, roles and password hashes of ASP.NET Core Identity. These keep their usual Identity names. |

A few rules are enforced by the database itself, not only by the code:

- **One open charge per merchant reference.** A unique index allows only one open or successful card charge for the same account and merchant reference.
- **Two updates can't overwrite each other.** If two requests change the same transaction at the same time, the second one fails instead of overwriting the first.
- **History can't be lost.** An account or a transaction that other rows point to can't be deleted.

### Configuration

Settings come from the `appsettings` files or from environment variables. The ones you're most likely to touch:

| Variable | What it does |
| --- | --- |
| `ConnectionStrings__Default` | The connection string of the PostgreSQL database. |
| `BootstrapAdmin__UserName`, `BootstrapAdmin__Password` | The first admin account, created when the API starts. |
| `Webhooks__Url`, `Webhooks__Secret` | Where to send status changes, and the secret to sign them with. Webhooks are off until both are set. |
| `Backend__ApiKey`, `Backend__UserId` | The key for the `X-Api-Key` login, and the user it acts as. Off until both are set. |
| `Cybersource__Currency`, `Cybersource__SurchargePercent` | Currency of payment links (default `TZS`) and the processing fee added to each fare (default 2%). |
| `AllSecure__CallbackUrl` | The address AllSecure should call back, for when the service can't work out its own public address. |
| `DataProtection__EncryptKeys` | Set to `true`, with a certificate path and password, to encrypt the app's keys with a certificate. The VM does this. |

## Run it on your own machine

The VM is the setup to use if you want to see it the way it's meant to run. For development, you need the .NET 10 SDK and a PostgreSQL server:

- Windows: `winget install Microsoft.DotNet.SDK.10` and `winget install --interactive PostgreSQL.PostgreSQL.17`. Add `C:\Program Files\PostgreSQL\17\bin` to `PATH` for `psql`.
- macOS: `brew install --cask dotnet-sdk` and `brew install postgresql@17`, then `brew services start postgresql@17`, and add `$(brew --prefix postgresql@17)/bin` to `PATH`.
- Ubuntu 24.04: `sudo apt install dotnet-sdk-10.0 postgresql`.

Give the API its own database user and database. Pick your own password. On macOS, leave out `-U postgres`. On Ubuntu, run them as `sudo -u postgres psql -c "..."`:

```
psql -U postgres -c "CREATE ROLE payment LOGIN PASSWORD 'choose-a-password'"
psql -U postgres -c "CREATE DATABASE payment_orchestrator OWNER payment"
```

Each app reads its settings from `appsettings.Development.json` in its project folder, or from environment variables (write the colon as two underscores). Two have to be right for your machine:

- For the API, `ConnectionStrings:Default`, for example `Host=localhost;Database=payment_orchestrator;Username=payment;Password=choose-a-password`.
- For the dashboard, `PaymentApi:BaseUrl`: `http://localhost:5008/`, where `dotnet run` starts the API.

Start the API in one terminal:

```
dotnet run --project PaymentOrchestrator
```

Then start the dashboard in a second terminal. In PowerShell:

```
$env:PaymentApi__BaseUrl = "http://localhost:5008/"; dotnet run --project PaymentOrchestrator.Web
```

In bash, it is `PaymentApi__BaseUrl=http://localhost:5008/ dotnet run --project PaymentOrchestrator.Web`.

The dashboard comes up on <http://localhost:5082>. In development mode you get interactive API docs at <http://localhost:5008/scalar>, two ready-made accounts, `admin` / `admin` and `user` / `user`, and a much looser password rule. None of that exists on the VM.

The Scalar page lists every route by area, with its description, and lets you try each call:

![The Scalar API docs in development mode](docs/screenshots/07-scalar.png)

To run the unit tests, use `dotnet test`. They cover the parts where a mistake would be expensive: how gateway answers are turned into a status, the callback signature check, webhook signing and retry timing, key encryption and the monitoring page. They don't need a database.

## Using the app

### The dashboard

Once you're logged in:

1. Go to **Admin → Gateway accounts** and save a Cybersource account for yourself. Since the gateway is faked, any values will do, as long as the secret key is valid Base64.
2. Go to **Cybersource → Payment links** and create a link. You get back a transaction with the status `RedirectRequired` and a (fake) link for the payer.
3. Press **Refresh** on that row. The fake gateway says the payer paid, so the transaction becomes `Succeeded`.
4. Press **Refund** on the same row to give the money back. The dashboard always refunds whatever is left of the payment. For a partial refund, use the API.

The AllSecure side has no pages in the dashboard. It's there in the API only. The dashboard also has a user guide under **Help → User guide (PDF)**.

### The API

On the VM, the API is under `https://<VM address>/api/`. On your own machine, it answers on <http://localhost:5008>. Log in first to get a token, then send it as a Bearer token. In bash, in the repository root, with the CA file of the Vagrant VM:

```
curl --cacert deploy/vagrant/.ca/rootCA.pem -X POST https://192.168.56.10/api/identity/login \
  -H "Content-Type: application/json" \
  -d '{"userName": "admin", "password": "<your admin password>"}'
curl --cacert deploy/vagrant/.ca/rootCA.pem https://192.168.56.10/api/me -H "Authorization: Bearer <accessToken>"
```

In PowerShell, use `Invoke-RestMethod`:

```
$login = Invoke-RestMethod -Method Post -Uri https://192.168.56.10/api/identity/login -ContentType application/json -Body '{"userName": "admin", "password": "<your admin password>"}'
Invoke-RestMethod -Uri https://192.168.56.10/api/me -Headers @{ Authorization = "Bearer $($login.accessToken)" }
```

| Area | What you can do |
| --- | --- |
| Identity | Log in, check who you are |
| Ledger | List your gateway accounts and all your transactions |
| Cybersource | Create a payment link, refresh its status, refund a payment |
| AllSecure | Save a card, list a customer's cards, charge a card, remove a card, refresh a status |
| Admin | Manage users, store gateway credentials for them, and see the monitoring status |

The Scalar page in development mode has the full detail, with a description for each route.

## Repository layout

```
PaymentOrchestrator/             The API: routes, database, gateways, background jobs
PaymentOrchestrator.Web/         The Blazor dashboard
PaymentOrchestrator.Contracts/   Request and response types shared by the two
PaymentOrchestrator.Tests/       Unit tests
deploy/vagrant/Vagrantfile       The Vagrant version
deploy/cloud-init/user-data.yaml The cloud-init version
deploy/common/provision.sh       Runs each step, then the smoke test
deploy/common/smoke-test.sh      Runs each check
deploy/common/steps/             One script for each part of the stack
deploy/common/checks/            One check for each step, and a shared login helper in lib/
deploy/common/files/             The config files that the steps install
docs/screenshots/                The screenshots of this README
docs/videos/                     The videos of the Vagrant and cloud-init setup
```

If you want to read the code, start with `ApiEndpoints.cs`. Almost every route is listed there with a plain description, and each one leads to the gateway class that does the work.

## Possible improvements

The project doesn't have these yet. Each one says what it would give and what it would cost.

**Deploy**

- **Build the app once, in a CI pipeline.** Today each VM installs the .NET SDK and compiles the app itself, which takes most of the deploy time. A GitHub Actions workflow could build and test the app on each push, and publish the API and the Web UI as release files for each tag. The VM would then download those files and install only the .NET runtime. *What it gives:* a much faster deploy, the exact same tested files on every VM, no compiler on the server, and a red cross on any commit that breaks the build or the tests. *What it costs:* the repository is private, so the VM needs a token to download the release files, and that would also make the Vagrant version need a token. A deploy also only works after CI has made the release, and both versions need a full retest.
- **Use Ansible in place of the shell steps.** Ansible is a tool where you write down how each server should look, and it makes the servers look that way. *What it gives:* you keep one list of servers, and one command sets up or updates all of them at once, whether it is a Multipass VM, a Vagrant VM or a server in a cloud. The token or any other secret is stored once, encrypted, next to that list. A new server is one more line in the list. *What it costs:* the shell steps already work and already skip what is done, so the gain is mostly for many servers. It is also a new tool to learn and test.
- **Put PostgreSQL on its own VM.** *What it gives:* the database and the apps can grow and fail apart from each other. *What it costs:* the database then needs a network port, a firewall rule and a password, which the single VM avoids.

**Monitoring and logging**

- **Send the alerts** by email or to a chat with Alertmanager. *What it gives:* someone hears about a problem without looking at the page. *What it costs:* a mail server or a chat to send to, which the project doesn't have.
- **Add dashboards** with Grafana. *What it gives:* the metrics as graphs over time. *What it costs:* one more service to install, secure and keep up to date.
- **Measure the app itself:** the requests, the errors and the response time of each API call. *What it gives:* a view of the app from the inside, not only from the probes. *What it costs:* code changes in the API and one more scrape target.
- **Collect the logs outside the VM.** *What it gives:* the logs survive the loss of the VM, and you can search all of them in one place. *What it costs:* a second server or service to store them.
- **Trace the requests** through the Web UI, the API and the database. *What it gives:* you see where the time of a slow request goes. *What it costs:* code changes in both apps and a place to store the traces.

**Backups**

- **Copy the dumps off the VM**, and the two key files once. *What it gives:* the data survives the loss of the VM. *What it costs:* a second storage place, and care to keep the key files apart from the dumps.
- **Test a full restore on a new VM** from time to time. *What it gives:* proof that a restore works on a clean machine, not only on the same VM. *What it costs:* time and a spare VM for each test.

**Security**

- **Use a public certificate.** *What it gives:* no browser warning and no CA import. *What it costs:* Let's Encrypt needs a domain that points to the server, and the project has none.
- **Rotate the encryption certificate** of the app from time to time. *What it gives:* a leaked old key stops being useful. *What it costs:* the old keys must still decrypt the data stored before the change.

## What this isn't

- **It doesn't take real payments.** The gateway calls are stand-ins. The request building and answer handling around them follow the real gateways, but the call in the middle goes nowhere.
- **The local setup isn't hardened for production.** It serves plain HTTP in development mode. The VM deploy is the hardened one.
