# Security policy

Bullseye records your cameras and holds their passwords. We take reports about its security seriously.

## Supported versions

Fixes go into the latest release. Update to it before you report, and check that the problem is still there.

Older releases and images built from `main` (`edge`) get no separate fixes. A fix reaches `edge` first and then the next
release.

## Report a vulnerability

Report it privately on GitHub:

1. Open the repository's **Security** tab.
2. Choose **Report a vulnerability**.
3. Fill in the form.

Only the maintainers see the report. We answer there, and the discussion stays private until a fix is out.

There is no e-mail address for security reports. Use the form.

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

- We confirm that we have the report.
- We tell you whether we can reproduce it, and what we plan.
- We fix it in a release, and say in the release notes that it was a security fix.
- We credit you in the advisory, unless you ask us not to.
