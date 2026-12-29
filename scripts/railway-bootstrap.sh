#!/usr/bin/env bash
set +x
set -euo pipefail

project=household
environment=production
service=app
allowed_key=Authentication__AllowedEmails
owner_key=Authentication__LegacyOwnerEmail
keys=(Authentication__Google__ClientId Authentication__Google__ClientSecret "$allowed_key" "$owner_key" OpenRouter__ApiKey)

say() { printf '%s\n' "$*"; }
die() { say "$*" >&2; exit 1; }
create=no
gmail_proof=no
for argument in "$@"; do
    case $argument in
        --create) create=yes ;;
        --gmail-proof) gmail_proof=yes ;;
        *) die 'Usage: scripts/railway-bootstrap.sh [--create] [--gmail-proof]' ;;
    esac
done
cd "$(dirname "${BASH_SOURCE[0]}")/.."
for command in railway node npm git; do
    command -v "$command" >/dev/null || die "Missing command: $command"
done
node -e 'process.exit(Number(process.versions.node.split(".")[0]) < 22 ? 1 : 0)' || die 'Use Node 22 or newer.'
# Older CLIs can't deploy one chosen commit, which is the last step below.
version=$(railway --version 2>/dev/null | grep -oE '[0-9]+\.[0-9]+\.[0-9]+' | head -n 1) || die 'Could not read the Railway CLI version.'
node -e '
    const [major, minor] = process.argv[1].split(".").map(Number);
    process.exit(major > 5 || (major === 5 && minor >= 71) ? 0 : 1);
' "$version" || die 'Use Railway CLI 5.71.0 or newer.'
commit=$(git rev-parse --verify 'origin/main^{commit}') || die 'Fetch main before setting up Railway.'
railway whoami >/dev/null 2>&1 || die 'Log in with railway login before running bootstrap.'
npm ci --prefix .railway --ignore-scripts --no-audit --no-fund --loglevel=error || die 'Could not install the pinned Railway SDK.'

if ! status=$(railway status --json 2>/dev/null); then
    case $(railway status --json 2>&1 || true) in
        *'No linked project'*|*'no linked project'*)
            [[ $create == yes ]] || die 'Link the existing household project, or use --create for a new project.'
            # Its output stays visible: it may ask for the workspace, and the project holds no variables yet.
            railway init --name "$project" || die 'Project creation failed; check Railway before retrying or link the project manually.'
            status=$(railway status --json 2>/dev/null) || die 'Could not read the new project link.'
            ;;
        *) die 'Could not check the Railway project link; no project was created.' ;;
    esac
fi

app_exists=$(node -e '
    const data = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
    const nodes = (value) => Array.isArray(value) ? value : value.edges.map(edge => edge.node);
    const environments = nodes(data.environments);
    if (data.name !== process.argv[1] || environments.length !== 1 || environments[0].name !== process.argv[2]) process.exit(1);
    console.log(nodes(data.services).some(service => service.name === "app") ? "yes" : "no");
' "$project" "$environment" <<< "$status" 2>/dev/null) || die 'Link only the dedicated household project with its single production environment.'
unset status

railway_app=(--service "$service" --environment "$environment")
# Railway redacts variable values in its plan, so the plan stays visible.
plan_config() {
    HOUSEHOLD_RAILWAY_PROVISION_ONLY=$1 railway config plan --environment "$environment" ||
        die 'Railway could not plan the household infrastructure.'
}
apply_config() {
    local output
    # Without --confirm-destructive, --yes cannot remove a resource or a variable.
    if ! output=$(HOUSEHOLD_RAILWAY_PROVISION_ONLY=$1 railway config apply --environment "$environment" --yes --json); then
        # The JSON may hold variable values, so print only Railway's reasons from it. The CLI's own stderr stays visible.
        node -e '
            const { applyResult } = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
            for (const diagnostic of applyResult.diagnostics) {
                const message = diagnostic?.message;
                if (typeof message === "string" && message.trim()) console.log(message);
            }
        ' <<< "$output" >&2 2>/dev/null || true
        die 'Railway could not apply the household infrastructure.'
    fi
}

postgres_proxies() {
    railway tcp-proxy list --service postgres --environment "$environment" --json 2>/dev/null | node -e '
        const { proxies } = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
        if (!Array.isArray(proxies)) process.exit(1);
        for (const proxy of proxies) console.log(proxy.id);
    ' 2>/dev/null
}
# A safeguard: Railway's own database template adds a public proxy; the plain image service in .railway/railway.ts has none.
close_postgres() {
    local ids id
    ids=$(postgres_proxies) || die 'Could not check that PostgreSQL has no public proxy.'
    for id in $ids; do
        say 'Removing the public proxy from PostgreSQL.'
        railway tcp-proxy delete "$id" --service postgres --environment "$environment" --yes >/dev/null ||
            die 'Could not remove the public proxy from PostgreSQL; remove it in Railway.'
    done
    ids=$(postgres_proxies) || die 'Could not check that PostgreSQL has no public proxy.'
    [[ -z $ids ]] || die 'PostgreSQL still has a public proxy; remove it in Railway and run bootstrap again.'
}
if [[ $app_exists == no ]]; then
    say 'Provisioning PostgreSQL and an app shell without a deploy source.'
    plan_config 1
    apply_config 1
    close_postgres
fi

public_domain() {
    railway domain list "${railway_app[@]}" --json 2>/dev/null | node -e '
        const data = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
        const domains = Array.isArray(data) ? data : data.serviceDomains ?? data.domains;
        if (!Array.isArray(domains)) process.exit(1);
        if (domains.length === 0) process.exit(0);
        const { domain } = typeof domains[0] === "string" ? { domain: domains[0] } : domains[0];
        if (domains.length !== 1 || !/^[a-z0-9-]+\.up\.railway\.app$/i.test(domain)) process.exit(1);
        console.log(domain);
    ' 2>/dev/null
}

domain=$(public_domain) || die 'Could not verify the app’s Railway domain.'
if [[ -z $domain ]]; then
    railway domain "${railway_app[@]}" --port 8080 >/dev/null || die 'Could not generate the app domain.'
    domain=$(public_domain) || die 'Could not verify the generated app domain.'
    [[ -n $domain ]] || die 'No app domain is available yet; run bootstrap again once it appears.'
fi
say "App: https://$domain"
say "Google authorized redirect URI: https://$domain/signin-google"
[[ $gmail_proof == no ]] || say "Gmail proof redirect URI, for its separate Google Cloud project: https://$domain/gmail-proof/callback"

# Read values only in-process, never print the listing, and pass new values on stdin only.
variable_status() {
    railway variable list "${railway_app[@]}" --json 2>/dev/null | node -e '
        const values = JSON.parse(require("node:fs").readFileSync(0, "utf8"));
        if (!values || typeof values !== "object" || Array.isArray(values)) process.exit(1);
        const key = process.argv[1];
        const value = values[key];
        // Railway lists a sealed variable without its value: it is set, and nobody can read it back.
        if (value === null) process.exit(0);
        if (typeof value !== "string" || !value.trim()) process.exit(3);
        const [allowedKey, ownerKey] = process.argv.slice(2);
        const validAddress = address => /^[^\s@,]+@[^\s@,]+$/.test(address);
        const addresses = values[allowedKey]?.toLowerCase().split(",").map(address => address.trim());
        if (key === allowedKey && (addresses.length > 2 || new Set(addresses).size !== addresses.length || addresses.some(address => !validAddress(address)))) process.exit(4);
        if (key === ownerKey && (!validAddress(value.trim()) || (addresses && !addresses.includes(value.trim().toLowerCase())))) process.exit(5);
    ' "$1" "$allowed_key" "$owner_key" 2>/dev/null
}

# Railway's own output stays hidden: it may repeat the value.
save_variable() {
    printf '%s' "$2" | railway variable set "$1" --stdin --skip-deploys "${railway_app[@]}" >/dev/null 2>&1 ||
        die 'Could not save an app variable in Railway.'
}

is_missing() {
    if variable_status "$1"; then
        return 1
    else
        case $? in
            3) return 0 ;;
            4) die 'The existing allowlist must contain one or two distinct addresses; correct it in Railway.' ;;
            5) die 'The legacy owner must be one address on the allowlist; correct it in Railway.' ;;
            *) die 'Could not check the app variables.' ;;
        esac
    fi
}

ask_variable() {
    local value
    IFS= read -rs -p "Enter $1 (hidden): " value || die 'Input stopped before deployment.'
    say ''
    [[ $value =~ [^[:space:]] ]] || die 'Required input was empty; no deployment requested.'
    save_variable "$1" "$value"
}

for key in "${keys[@]}"; do
    is_missing "$key" || continue
    ask_variable "$key"
    variable_status "$key" || die 'Railway requires the sign-in and OpenRouter settings, one or two allowed addresses, and a legacy owner on the allowlist before deployment.'
done

push_public=Push__PublicKey
push_private=Push__PrivateKey
if is_missing "$push_public"; then
    is_missing "$push_private" || die "Missing $push_public. Remove $push_private in Railway and rerun bootstrap to generate a matching pair."
    pair=$(node -e '
        const pair = require("node:crypto").createECDH("prime256v1");
        pair.generateKeys();
        const scalar = pair.getPrivateKey();
        console.log(pair.getPublicKey().toString("base64url"), Buffer.concat([Buffer.alloc(32 - scalar.length), scalar]).toString("base64url"));
    ' 2>/dev/null) || die 'Could not generate the Web Push keys.'
    read -r public_value private_value <<< "$pair"
    save_variable "$push_public" "$public_value"
    save_variable "$push_private" "$private_value"
    unset pair public_value private_value
    say 'Generated and saved the Web Push key pair.'
else
    if is_missing "$push_private"; then
        die "Missing $push_private. Remove $push_public in Railway and rerun bootstrap to generate a matching pair."
    fi
fi

if [[ $gmail_proof == yes ]]; then
    for key in GmailProof__MailboxEmail GmailProof__ClientId GmailProof__ClientSecret; do
        is_missing "$key" || continue
        ask_variable "$key"
    done
    # Only when missing: a new key would make the saved grant unreadable.
    if is_missing GmailProof__EncryptionKey; then
        generated=$(node -e 'process.stdout.write(require("node:crypto").randomBytes(32).toString("base64"))') ||
            die 'Could not generate the encryption key.'
        save_variable GmailProof__EncryptionKey "$generated"
        unset generated
        say 'Generated and saved GmailProof__EncryptionKey.'
    fi
fi

plan_config 0
say 'The app will be connected to the repository and deployed from origin/main.'
read -r -p 'Continue? [y/N] ' answer
[[ $answer == y || $answer == Y ]] || die 'No deployment requested.'
apply_config 0
close_postgres
railway redeploy "${railway_app[@]}" --commit "$commit" --yes >/dev/null || die 'Could not request the app deployment; check its status in Railway.'
say 'Check the deployment, switch off GitHub automatic deploys on app, and create the production project token for the factory.'
