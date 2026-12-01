# Security policy

Bullseye records your cameras and holds their passwords. We take reports about its security seriously.

Bullseye is pre-release and has had no independent security review. Do not expose it directly to the internet; put it
behind a VPN or a reverse proxy you trust, as [Installation](docs/src/content/docs/installation.md#behind-a-reverse-proxy)
describes.

## Supported versions

| Version | Gets security fixes |
| --- | --- |
| The latest release | Yes |
| Older releases | No. Update to the latest release |
| Prereleases (`beta`) | Only through the next prerelease or release |
| Images built from `main` (`edge`) | No separate fixes. A fix reaches `edge` first, then the next release |

Update to the latest release before you report, and check that the problem is still there. Before 1.0, only the latest
release is supported.

## Report a vulnerability

Report it privately on GitHub:

1. Open the repository's **Security** tab.
2. Choose **Report a vulnerability**.
3. Fill in the form.

Only the maintainers see the report. We answer there, and the discussion stays private until a fix is out.

There is no e-mail address for security reports. Use the form.

## Scope

In scope:

- the container image: the recorder, the control plane, the AI host and the supervisor;
- the HTTP API and the web app, sign-in and sessions, users, permissions and camera scopes;
- the server's own certificate authority and certificates, share links and push notifications;
- how camera passwords and the keys in `/data/keys` are stored;
- `install.sh`, the updater container, and the signatures and checksums of the releases and images;
- the module and model checks: a model or module file that Bullseye installs although it should refuse it.

Out of scope:

- vulnerabilities in the cameras themselves or their firmware;
- the third-party AI models' own behaviour, such as a wrong detection or match;
- an installation exposed to the internet without a reverse proxy, or with settings the documentation says not to use,
  such as `--skip-signature-check`;
- attacks that need an admin account, or root or Docker access on the server, unless they reach further than that
  already gives;
- the updater's control of Docker, which is documented: it holds the Docker socket, and is off unless you turn it on;
- denial of service by flooding the server with traffic.

If you are not sure whether something is in scope, report it.

## What to include

- The version: `docker compose exec bullseye dotnet /app/control/Bullseye.Control.Host.dll --version`.
- How you installed it: the install script, or the compose file by hand. Say if it runs behind a reverse proxy.
- What an attacker can do, and what they need first: network access, an account, a role.
- The steps to reproduce it, as short as you can make them.
- A proof of concept, if you have one.
- Any log lines that show it. Remove your own addresses, user names, passwords and tokens first.

## What not to post publicly

Until a fix is released, do not post any of this in an issue, a pull request, a discussion or anywhere else:

- the vulnerability, or a hint at it;
- steps to reproduce it, or a proof of concept;
- logs, captures or screenshots that show it.

Do not test against a server that is not yours.

## After you report

Bullseye has one maintainer, so answers come as fast as one person can give them.

- We confirm that we have the report.
- We tell you whether we can reproduce it, and what we plan.
- We fix it in a release, and its notes list the fix under Security.
