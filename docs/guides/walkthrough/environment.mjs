// A private, disposable EISC for the guides: its own PostgreSQL cluster on a free
// port, synthetic data only, and everything removed at the end. It never touches an
// installed PostgreSQL service, its passwords, or the eisc and eisc_demo databases.
import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { chmodSync, chownSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const windows = process.platform === 'win32';
const root = !windows && process.getuid() === 0;
const exe = name => windows ? `${name}.exe` : name;

export const repo = resolve(process.env.EISC_GUIDES_REPO ?? join(import.meta.dirname, '../../..'));

function run(command, args, { input, cwd = repo, env = {}, asPostgres = false } = {}) {
  if (asPostgres && root) [command, args] = ['runuser', ['-u', 'postgres', '--', command, ...args]];
  // Output goes to files or the parent, never to a pipe a server could keep open.
  const result = spawnSync(command, args, {
    input, cwd, encoding: 'utf8', windowsHide: true, maxBuffer: 1 << 26, env: { ...process.env, ...env }
  });
  assert.equal(result.status, 0, `${command} ${args[0]} failed: ${result.error ?? ''}${result.stderr}${result.stdout}`);
  return result.stdout.trim();
}

function postgresBin() {
  if (process.env.EISC_GUIDES_POSTGRES_BIN) return process.env.EISC_GUIDES_POSTGRES_BIN;
  const base = windows ? 'C:\\Program Files\\PostgreSQL' : '/usr/lib/postgresql';
  const versions = existsSync(base) ? readdirSync(base).filter(name => /^\d+$/.test(name)).sort((a, b) => b - a) : [];
  const found = versions.map(name => join(base, name, 'bin')).find(bin => existsSync(join(bin, exe('initdb'))));
  assert.ok(found, 'PostgreSQL was not found. Set EISC_GUIDES_POSTGRES_BIN.');
  return found;
}

export async function freePort() {
  const server = createServer();
  await new Promise((ok, no) => { server.once('error', no); server.listen(0, '127.0.0.1', ok); });
  const { port } = server.address();
  await new Promise(ok => server.close(ok));
  return port;
}

export async function prepare(results) {
  const bin = postgresBin();
  const work = mkdtempSync(join(tmpdir(), 'eisc-guides-'));
  const data = join(work, 'pg', 'data');
  mkdirSync(join(work, 'pg'));
  const owner = root ? ['-u', '-g'].map(kind => Number(run('id', [kind, 'postgres']))) : [];
  if (root) {
    chmodSync(work, 0o711);
    chownSync(join(work, 'pg'), ...owner);
  }
  const password = randomBytes(18).toString('hex');
  const port = await freePort();
  const passwordFile = join(work, 'pg', 'pw');
  writeFileSync(passwordFile, password);
  if (root) chownSync(passwordFile, ...owner);

  const stop = () => {
    spawnSync(...(root ? ['runuser', ['-u', 'postgres', '--', join(bin, 'pg_ctl'), '-D', data, '-m', 'immediate', '-w', 'stop']]
      : [join(bin, exe('pg_ctl')), ['-D', data, '-m', 'immediate', '-w', 'stop']]), { stdio: 'ignore', windowsHide: true, cwd: work });
    rmSync(work, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 });
  };

  try {
    const pg = { asPostgres: true, cwd: join(work, 'pg') };
    run(join(bin, exe('initdb')), ['-D', data, '-U', 'postgres', '-A', 'scram-sha-256', `--pwfile=${passwordFile}`, '-E', 'UTF8', '--no-sync', '--locale=C'], pg);
    const socket = windows ? '' : ` -c unix_socket_directories=${join(work, 'pg')}`;
    const started = spawnSync(...(root ? ['runuser', ['-u', 'postgres', '--', join(bin, 'pg_ctl')]] : [join(bin, exe('pg_ctl')), []])
      .map((item, index) => index === 0 ? item : [...item, '-D', data, '-l', join(work, 'pg', 'log'), '-w', '-o',
        `-p ${port} -c listen_addresses=127.0.0.1 -c fsync=off${socket}`, 'start']),
    { stdio: 'ignore', windowsHide: true, cwd: join(work, 'pg') });
    assert.equal(started.status, 0, 'The private PostgreSQL did not start.');

    const database = `eisc_accept_${randomBytes(6).toString('hex')}`;
    const certificatePassword = randomBytes(18).toString('hex');
    Object.assign(process.env, {
      PGPASSWORD: password, PGPORT: String(port),
      EISC_INTERACTIVE_PSQL: join(bin, exe('psql')), EISC_INTERACTIVE_DATABASE: database,
      EISC_INTERACTIVE_DIRECTORY: work, EISC_INTERACTIVE_RESULTS: results,
      EISC_INTERACTIVE_API: join(repo, 'src/EI.Api/bin/Debug/net9.0/EI.Api.dll'),
      EISC_INTERACTIVE_DOTNET: 'dotnet', EISC_INTERACTIVE_WEB_ROOT: join(repo, 'web/dist'),
      EISC_INTERACTIVE_ADMIN_PASSWORD: randomBytes(18).toString('base64'),
      EISC_INTERACTIVE_ADMIN_SECRET: randomBytes(20).toString('base64'),
      EISC_INTERACTIVE_CERTIFICATE_PASSWORD: certificatePassword, Api__ServerCertificatePassword: certificatePassword,
      EISC_ACCEPTANCE_DATABASE: database, EISC_M2_DB_PASSWORD: password,
      ConnectionStrings__RuntimeDb: `Host=127.0.0.1;Port=${port};Database=${database};Username=eisc_app;Password=${password};Pooling=true`
    });
    const psql = (db, args, input) => run(join(bin, exe('psql')),
      ['-h', '127.0.0.1', '-U', 'postgres', '-d', db, '-X', '-q', '-v', 'ON_ERROR_STOP=1', ...args], { input, env: { PGCLIENTENCODING: 'UTF8' } });
    const file = path => psql(database, ['-f', path]);

    // The steps of Initialize-EiscPostgres.ps1 and Invoke-InteractiveAcceptance.ps1.
    psql('postgres', ['-c', `CREATE DATABASE ${database}`]);
    psql(database, [], `CREATE ROLE eisc_app LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '${password}';`);
    const migrations = process.env.EISC_GUIDES_MIGRATIONS ?? join(work, 'migrations.sql');
    if (!existsSync(migrations)) run('dotnet', ['ef', 'migrations', 'script', '--idempotent', '--no-build', '--project', 'src/EI.Data',
      '--startup-project', 'src/EI.Data', '--output', migrations]);
    psql(database, [], readFileSync(migrations, 'utf8').replace(/^\uFEFF/, ''));
    psql(database, [], 'CREATE ROLE eisc_runtime NOLOGIN; GRANT eisc_runtime TO eisc_app;');
    file(join(repo, 'deploy/sql/provision-runtime-role.sql'));
    file(join(repo, 'tests/seed/DEMO-001.sql'));
    file(join(repo, 'deploy/sql/prepare-demo-workspace.sql'));
    run('dotnet', [process.env.EISC_INTERACTIVE_API, '--prepare-demo-billing']);
    file(join(repo, 'deploy/sql/prepare-demo-workspace.sql'));
    run('dotnet', [join(repo, 'src/EI.Tests.Persistence/bin/Debug/net9.0/EI.Tests.Persistence.dll'), '--prepare-interactive']);
    return { work, stop };
  } catch (error) { stop(); throw error; }
}
