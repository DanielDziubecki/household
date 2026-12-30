import { bucket, defineRailway, empty, github, project, service, volume } from "railway/iac";

const region = "europe-west4-drams3a"; // EU West (Amsterdam)

export default defineRailway(() => {
  const data = volume("postgres-data", { region, sizeMB: 5000 });
  // Keep the existing private service and volume; do not use Railway's database template.
  const postgres = service("postgres", {
    source: github("DanielDziubecki/household", { branch: "main", rootDirectory: "/.railway/postgres" }),
    build: { builder: "DOCKERFILE", dockerfilePath: "Dockerfile", watchPatterns: ["/.railway/postgres/**"] },
    regions: { [region]: 1 },
    volumeMounts: { "/var/lib/postgresql/data": data },
    env: {
      PGDATA: "/var/lib/postgresql/data/pgdata",
      POSTGRES_USER: "household",
      POSTGRES_DB: "household",
      POSTGRES_PASSWORD: {
        generator: "secret(32, \"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789\")",
        preserveExisting: true,
      },
    },
  });

  const provisionOnly = process.env.HOUSEHOLD_RAILWAY_PROVISION_ONLY === "1";
  // Bootstrap needs an app domain before Google issues credentials; don't deploy the empty shell.
  const app = provisionOnly ? service("app", { source: empty() }) : service("app", {
    source: github("DanielDziubecki/household", { branch: "main" }),
    build: { builder: "DOCKERFILE", dockerfilePath: "src/Household.Web/Dockerfile" },
    preDeploy: "dotnet Household.Web.dll --migrate",
    healthcheck: "/health",
    healthcheckTimeout: 120,
    regions: { [region]: 1 },
    env: {
      ASPNETCORE_URLS: "http://0.0.0.0:8080",
      PORT: "8080",
      Database__MigrateOnStartup: "false",
      Hosting__BehindHttpsProxy: "true",
      AllowedHosts: "${{RAILWAY_PUBLIC_DOMAIN}};healthcheck.railway.app",
      Push__Subject: "https://${{RAILWAY_PUBLIC_DOMAIN}}",
      ConnectionStrings__Household:
        `Host=${postgres.env.RAILWAY_PRIVATE_DOMAIN};Port=5432;Database=${postgres.env.POSTGRES_DB};` +
        `Username=${postgres.env.POSTGRES_USER};Password=${postgres.env.POSTGRES_PASSWORD}`,
    },
  });

  const backupBucket = bucket("household-backups", { region: "ams" });
  const backup = service("postgres-backup", {
    source: github("DanielDziubecki/household", { branch: "main", rootDirectory: "/.railway/backup" }),
    build: { builder: "DOCKERFILE", dockerfilePath: "Dockerfile" },
    deploy: { cronSchedule: "0 2 * * *", restartPolicyType: "NEVER" },
    regions: { [region]: 1 },
    env: {
      PGHOST: postgres.env.RAILWAY_PRIVATE_DOMAIN,
      PGPORT: "5432",
      PGDATABASE: postgres.env.POSTGRES_DB,
      PGUSER: postgres.env.POSTGRES_USER,
      PGPASSWORD: postgres.env.POSTGRES_PASSWORD,
    },
  });

  return project("household", {
    environments: ["production"],
    variables: {
      managed: true,
      ignore: [
        "RAILWAY_*", "app/Authentication__*", "app/OpenRouter__*", "app/GmailProof__*", "app/BackupStatus__*", "app/Push__PublicKey", "app/Push__PrivateKey",
        "postgres-backup/BACKUP_BUCKET", "postgres-backup/AWS_*",
      ],
    },
    resources: provisionOnly ? [data, postgres, app] : [data, postgres, app, backupBucket, backup],
  });
});
