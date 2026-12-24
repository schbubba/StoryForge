import { test as base, expect } from '@playwright/test';
import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import https from 'node:https';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';

export const TEST_OWNER_NAME = 'owner';
export const TEST_OWNER_PASSWORD = 'E2E test owner password 2026';

export type E2eHarness = {
  repoRoot: string;
  runtimeUrl: string;
  tempRoot: string;
  local: {
    baseURL: string;
    setupToken: string;
    dataDir: string;
    logPath: string;
  };
  network: {
    baseURL: string;
    dataDir: string;
    logPath: string;
  };
};

export type SettingsHarness = {
  repoRoot: string;
  baseURL: string;
  runtimeUrl: string;
  dataDir: string;
  logPath: string;
};

type RunningProcess = {
  child: ChildProcess;
  logPath: string;
};

function findRepoRoot(): string {
  let current = process.cwd();
  for (let depth = 0; depth < 8; depth += 1) {
    if (
      fs.existsSync(path.join(current, 'ui', 'package.json')) &&
      fs.existsSync(path.join(current, 'dotnet', 'src', 'StoryForge.App')) &&
      fs.existsSync(path.join(current, 'scripts', 'serve_mock_inference.py'))
    ) {
      return current;
    }
    const parent = path.dirname(current);
    if (parent === current) {
      break;
    }
    current = parent;
  }
  throw new Error(
    `Could not find the repository root from ${process.cwd()}. Run the E2E tests from the ui directory or the repository root.`,
  );
}

function findHostDll(repoRoot: string): string {
  const configured = process.env.E2E_HOST_DLL;
  if (configured) {
    const resolved = path.resolve(configured);
    if (!fs.existsSync(resolved)) {
      throw new Error(`E2E_HOST_DLL does not exist: ${resolved}`);
    }
    return resolved;
  }
  const candidates = [
    path.join(
      repoRoot,
      'dotnet',
      'src',
      'StoryForge.App',
      'bin',
      'Release',
      'net8.0',
      'StoryForge.App.dll',
    ),
    path.join(
      repoRoot,
      'dotnet',
      'src',
      'StoryForge.App',
      'bin',
      'Debug',
      'net8.0',
      'StoryForge.App.dll',
    ),
  ];
  const found = candidates.find((candidate) => fs.existsSync(candidate));
  if (!found) {
    throw new Error(
      'StoryForge.App.dll was not found. Build the host first: dotnet build dotnet/src/StoryForge.App/StoryForge.App.csproj -c Release',
    );
  }
  return found;
}

function findPython(repoRoot: string): string {
  if (process.env.E2E_PYTHON) {
    return process.env.E2E_PYTHON;
  }
  if (process.platform === 'win32') {
    const venv = path.resolve(repoRoot, '..', '..', '.venv', 'Scripts', 'python.exe');
    if (fs.existsSync(venv)) {
      return venv;
    }
  }
  return 'python';
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function freePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      if (address === null || typeof address === 'string') {
        server.close();
        reject(new Error('Could not allocate a loopback port.'));
        return;
      }
      const { port } = address;
      server.close((error) => {
        if (error) {
          reject(error);
        } else {
          resolve(port);
        }
      });
    });
  });
}

function logTail(logPath: string, maxChars = 6000): string {
  try {
    const text = fs.readFileSync(logPath, 'utf8');
    return text.length > maxChars ? text.slice(-maxChars) : text;
  } catch {
    return '(no log)';
  }
}

function startProcess(
  command: string,
  args: string[],
  options: { cwd: string; env?: NodeJS.ProcessEnv; logPath: string },
): RunningProcess {
  const stream = fs.createWriteStream(options.logPath, { flags: 'a' });
  const child = spawn(command, args, {
    cwd: options.cwd,
    env: options.env,
    stdio: ['ignore', 'pipe', 'pipe'],
    windowsHide: true,
  });
  child.stdout?.pipe(stream);
  child.stderr?.pipe(stream);
  child.once('exit', () => stream.end());
  child.once('error', (error) => {
    stream.write(`\nspawn error: ${error.message}\n`);
    stream.end();
  });
  return { child, logPath: options.logPath };
}

async function stopProcess(processHandle: RunningProcess | null): Promise<void> {
  if (processHandle === null) {
    return;
  }
  const { child } = processHandle;
  if (child.exitCode !== null || child.pid === undefined) {
    return;
  }
  if (process.platform === 'win32') {
    spawnSync('taskkill', ['/pid', String(child.pid), '/T', '/F'], {
      stdio: 'ignore',
      windowsHide: true,
    });
  } else {
    child.kill('SIGTERM');
  }
  for (let attempt = 0; attempt < 50; attempt += 1) {
    if (child.exitCode !== null) {
      return;
    }
    await sleep(100);
  }
  if (process.platform !== 'win32') {
    child.kill('SIGKILL');
  }
  await sleep(200);
}

async function requestUrl(
  url: string,
  allowSelfSigned = false,
): Promise<{ status: number; body: string } | null> {
  const target = new URL(url);
  const transport = target.protocol === 'https:' ? https : http;
  return new Promise((resolve) => {
    const request = transport.get(
      target,
      {
        timeout: 2000,
        rejectUnauthorized: !allowSelfSigned,
      },
      (response) => {
        let body = '';
        response.setEncoding('utf8');
        response.on('data', (chunk) => {
          body += chunk;
        });
        response.on('end', () => {
          resolve({ status: response.statusCode ?? 0, body });
        });
      },
    );
    request.on('timeout', () => {
      request.destroy();
      resolve(null);
    });
    request.on('error', () => resolve(null));
  });
}

async function waitFor(
  check: () => Promise<boolean>,
  description: string,
  timeoutMs: number,
  running: RunningProcess[] | RunningProcess,
): Promise<void> {
  const processes = Array.isArray(running) ? running : [running];
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    for (const processHandle of processes) {
      if (processHandle.child.exitCode !== null) {
        throw new Error(
          `${description}: process exited before ready.\n${logTail(processHandle.logPath)}`,
        );
      }
    }
    try {
      if (await check()) {
        return;
      }
    } catch {
      // Keep polling until the timeout.
    }
    await sleep(250);
  }
  const logs = processes
    .map((processHandle) => `${processHandle.logPath}:\n${logTail(processHandle.logPath)}`)
    .join('\n\n');
  throw new Error(`Timed out after ${timeoutMs}ms waiting for ${description}.\n${logs}`);
}

async function waitForFile(
  filePath: string,
  description: string,
  timeoutMs: number,
  running: RunningProcess,
): Promise<string> {
  let value = '';
  await waitFor(
    async () => {
      if (!fs.existsSync(filePath)) {
        return false;
      }
      value = fs.readFileSync(filePath, 'utf8').trim();
      return value.length > 0;
    },
    description,
    timeoutMs,
    running,
  );
  return value;
}

function copyDirectory(source: string, destination: string): void {
  fs.mkdirSync(destination, { recursive: true });
  for (const entry of fs.readdirSync(source, { withFileTypes: true })) {
    const from = path.join(source, entry.name);
    const to = path.join(destination, entry.name);
    if (entry.isDirectory()) {
      copyDirectory(from, to);
    } else if (entry.isFile()) {
      fs.copyFileSync(from, to);
    }
  }
}

function stageWorkflows(repoRoot: string, tempRoot: string): string {
  const staged = path.join(tempRoot, 'workflows');
  fs.mkdirSync(staged, { recursive: true });
  for (const root of [
    path.join(repoRoot, 'workflows'),
    path.join(repoRoot, 'ui', 'e2e', 'fixtures', 'workflows'),
  ]) {
    if (!fs.existsSync(root)) {
      continue;
    }
    for (const entry of fs.readdirSync(root, { withFileTypes: true })) {
      if (
        !entry.isDirectory() ||
        !fs.existsSync(path.join(root, entry.name, 'workflow.yaml'))
      ) {
        continue;
      }
      copyDirectory(path.join(root, entry.name), path.join(staged, entry.name));
    }
  }
  return staged;
}

function hostArgs(
  dataDir: string,
  uiDir: string,
  workflowsDir: string,
  port: number,
  mode: 'local' | 'network',
): string[] {
  const args = [
    'web',
    '--mode',
    mode,
    '--host',
    '127.0.0.1',
    '--port',
    String(port),
    '--data',
    dataDir,
    '--ui',
    uiDir,
    '--workflows',
    workflowsDir,
  ];
  if (mode === 'network') {
    args.push('--create-cert');
  }
  return args;
}

function hostEnvironment(runtimeUrl: string): NodeJS.ProcessEnv {
  return {
    ...process.env,
    STORYFORGE__INFERENCE__BASEADDRESS: runtimeUrl,
    // The serial E2E suite reuses one test host across many pages and scans;
    // keep the limiter active but high enough that normal suite traffic is not
    // throttled. Rate-limit behavior has its own unit and API tests.
    STORYFORGE__RATELIMITING__REQUESTSPERMINUTE: '100000',
    STORYFORGE__RATELIMITING__EXPENSIVEREQUESTSPERMINUTE: '100000',
    DOTNET_NOLOGO: '1',
    DOTNET_CLI_TELEMETRY_OPTOUT: '1',
  };
}

type HarnessContext = {
  repoRoot: string;
  hostDll: string;
  python: string;
  uiDir: string;
  workflowsDir: string;
  tempRoot: string;
  processes: RunningProcess[];
  addProcess: (running: RunningProcess) => RunningProcess;
};

async function createContext(): Promise<HarnessContext> {
  const repoRoot = findRepoRoot();
  const hostDll = findHostDll(repoRoot);
  const python = findPython(repoRoot);
  const uiDir = path.join(repoRoot, 'ui', 'dist');
  if (!fs.existsSync(path.join(uiDir, 'index.html'))) {
    throw new Error(
      `The built UI was not found at ${uiDir}. Run "npm run build" in ui/ first.`,
    );
  }
  const tempRoot = fs.mkdtempSync(path.join(os.tmpdir(), 'storyforge-e2e-'));
  const workflowsDir = stageWorkflows(repoRoot, tempRoot);
  const processes: RunningProcess[] = [];
  return {
    repoRoot,
    hostDll,
    python,
    uiDir,
    workflowsDir,
    tempRoot,
    processes,
    addProcess: (running) => {
      processes.push(running);
      return running;
    },
  };
}

async function cleanupContext(context: HarnessContext): Promise<void> {
  for (const processHandle of [...context.processes].reverse()) {
    await stopProcess(processHandle);
  }
  if (process.env.E2E_KEEP_TEMP !== '1') {
    for (let attempt = 0; attempt < 10; attempt += 1) {
      try {
        fs.rmSync(context.tempRoot, { recursive: true, force: true });
        break;
      } catch {
        await sleep(300);
      }
    }
  }
}

async function startMockRuntime(
  context: HarnessContext,
  options: {
    label: string;
    runtimeName: string;
    port: number;
    catalogProviders?: boolean;
  },
): Promise<string> {
  const inferenceData = path.join(
    context.tempRoot,
    `${options.runtimeName}-inference`,
  );
  fs.mkdirSync(inferenceData, { recursive: true });
  const runtimeUrl = `http://127.0.0.1:${options.port}`;
  const args = [
    path.join(context.repoRoot, 'ui', 'e2e', 'support', 'mock_runtime.py'),
    '--port',
    String(options.port),
  ];
  if (options.catalogProviders) {
    args.push('--catalog-providers');
  }
  const runtime = context.addProcess(
    startProcess(context.python, args, {
      cwd: context.repoRoot,
      env: {
        ...process.env,
        INFERENCE_DATABASE_PATH: path.join(inferenceData, 'inference.db'),
        INFERENCE_ARTIFACT_ROOT: path.join(inferenceData, 'artifacts'),
        INFERENCE_LOG_LEVEL: 'WARNING',
      },
      logPath: path.join(
        context.tempRoot,
        `${options.runtimeName}-runtime.log`,
      ),
    }),
  );
  await waitFor(
    async () => {
      const response = await requestUrl(`${runtimeUrl}/v1/health`);
      if (response === null) {
        return false;
      }
      // With catalog providers and no credentials all providers are disabled,
      // so that runtime reports unhealthy with HTTP 503 while its routes work.
      const statusAccepted =
        response.status === 200 ||
        (options.catalogProviders === true && response.status === 503);
      return (
        statusAccepted &&
        response.body.includes('"workflow_step_contract_version":"1.1.0"')
      );
    },
    `the ${options.label} mock inference runtime`,
    30_000,
    runtime,
  );
  return runtimeUrl;
}

async function startNetworkHost(
  context: HarnessContext,
  options: {
    label: string;
    dataDirName: string;
    logPrefix: string;
    runtimeUrl: string;
    setupPort: number;
    networkPort: number;
    readiness: (status: unknown) => boolean;
  },
): Promise<{ baseURL: string; dataDir: string; logPath: string }> {
  const { repoRoot, hostDll, uiDir, workflowsDir, tempRoot, addProcess } =
    context;
  const dataDir = path.join(tempRoot, options.dataDirName);
  let setupHost: RunningProcess | null = null;
  try {
    setupHost = addProcess(
      startProcess(
        'dotnet',
        [
          hostDll,
          ...hostArgs(
            dataDir,
            uiDir,
            workflowsDir,
            options.setupPort,
            'local',
          ),
        ],
        {
          cwd: repoRoot,
          env: hostEnvironment(options.runtimeUrl),
          logPath: path.join(tempRoot, `${options.logPrefix}-setup.log`),
        },
      ),
    );
    await waitFor(
      async () => {
        const response = await requestUrl(
          `http://127.0.0.1:${options.setupPort}/api/info`,
        );
        return response !== null && response.status === 200;
      },
      `the ${options.label} owner setup host`,
      45_000,
      setupHost,
    );
    const setupToken = await waitForFile(
      path.join(dataDir, 'setup-token'),
      `the ${options.label} setup token file`,
      15_000,
      setupHost,
    );
    const setupResponse = await fetch(
      `http://127.0.0.1:${options.setupPort}/api/auth/setup`,
      {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          token: setupToken,
          name: TEST_OWNER_NAME,
          password: TEST_OWNER_PASSWORD,
        }),
      },
    );
    if (!setupResponse.ok) {
      throw new Error(
        `Owner setup for the ${options.label} failed with HTTP ${setupResponse.status}: ${await setupResponse.text()}`,
      );
    }
    await stopProcess(setupHost);
    setupHost = null;

    const networkHost = addProcess(
      startProcess(
        'dotnet',
        [
          hostDll,
          ...hostArgs(
            dataDir,
            uiDir,
            workflowsDir,
            options.networkPort,
            'network',
          ),
        ],
        {
          cwd: repoRoot,
          env: hostEnvironment(options.runtimeUrl),
          logPath: path.join(tempRoot, `${options.logPrefix}-network.log`),
        },
      ),
    );
    const baseURL = `https://127.0.0.1:${options.networkPort}`;
    await waitFor(
      async () => {
        const response = await requestUrl(`${baseURL}/api/info`, true);
        return response !== null && response.status === 200;
      },
      `the ${options.label} network host`,
      45_000,
      networkHost,
    );
    await waitFor(
      async () => {
        const response = await requestUrl(
          `${baseURL}/api/health/ready/summary`,
          true,
        );
        if (response === null || response.status !== 200) {
          return false;
        }
        try {
          const { status } = JSON.parse(response.body) as {
            status?: unknown;
          };
          return options.readiness(status);
        } catch {
          return false;
        }
      },
      `the ${options.label} readiness check`,
      30_000,
      networkHost,
    );
    return { baseURL, dataDir, logPath: networkHost.logPath };
  } catch (error) {
    await stopProcess(setupHost);
    throw error;
  }
}

async function createHarness(): Promise<{
  harness: E2eHarness;
  cleanup: () => Promise<void>;
}> {
  const context = await createContext();
  try {
    const runtimePort = await freePort();
    const localPort = await freePort();
    const setupPort = await freePort();
    const networkPort = await freePort();
    const runtimeUrl = await startMockRuntime(context, {
      label: 'main',
      runtimeName: 'main',
      port: runtimePort,
    });

    const localData = path.join(context.tempRoot, 'local-data');
    const localHost = context.addProcess(
      startProcess(
        'dotnet',
        [
          context.hostDll,
          ...hostArgs(
            localData,
            context.uiDir,
            context.workflowsDir,
            localPort,
            'local',
          ),
        ],
        {
          cwd: context.repoRoot,
          env: hostEnvironment(runtimeUrl),
          logPath: path.join(context.tempRoot, 'host-local.log'),
        },
      ),
    );
    await waitFor(
      async () => {
        const response = await requestUrl(
          `http://127.0.0.1:${localPort}/api/info`,
        );
        return response !== null && response.status === 200;
      },
      'the local setup host',
      45_000,
      localHost,
    );
    const localSetupToken = await waitForFile(
      path.join(localData, 'setup-token'),
      'the local setup token file',
      15_000,
      localHost,
    );
    const network = await startNetworkHost(context, {
      label: 'network host',
      dataDirName: 'network-data',
      logPrefix: 'host-network',
      runtimeUrl,
      setupPort,
      networkPort,
      readiness: (status) => status === 'ready',
    });
    const harness: E2eHarness = {
      repoRoot: context.repoRoot,
      runtimeUrl,
      tempRoot: context.tempRoot,
      local: {
        baseURL: `http://127.0.0.1:${localPort}`,
        setupToken: localSetupToken,
        dataDir: localData,
        logPath: localHost.logPath,
      },
      network,
    };
    return { harness, cleanup: () => cleanupContext(context) };
  } catch (error) {
    await cleanupContext(context);
    throw error;
  }
}

async function createSettingsHarness(): Promise<{
  harness: SettingsHarness;
  cleanup: () => Promise<void>;
}> {
  const context = await createContext();
  try {
    const runtimePort = await freePort();
    const setupPort = await freePort();
    const networkPort = await freePort();
    // The provider settings and connections routes need the catalog's
    // integration list, which an injected mock provider does not resolve.
    const runtimeUrl = await startMockRuntime(context, {
      label: 'settings',
      runtimeName: 'settings',
      port: runtimePort,
      catalogProviders: true,
    });
    const network = await startNetworkHost(context, {
      label: 'settings host',
      dataDirName: 'settings-data',
      logPrefix: 'host-settings',
      runtimeUrl,
      setupPort,
      networkPort,
      // The settings runtime has no enabled provider, so the host health
      // status is degraded while its routes stay usable.
      readiness: (status) => typeof status === 'string',
    });
    const harness: SettingsHarness = {
      repoRoot: context.repoRoot,
      runtimeUrl,
      ...network,
    };
    return { harness, cleanup: () => cleanupContext(context) };
  } catch (error) {
    await cleanupContext(context);
    throw error;
  }
}

export const test = base.extend<object, { harness: E2eHarness }>({
  harness: [
    async ({}, use) => {
      const { harness, cleanup } = await createHarness();
      try {
        await use(harness);
      } finally {
        await cleanup();
      }
    },
    { scope: 'worker', timeout: 180_000 },
  ],
});

export const settingsTest = base.extend<
  object,
  { settingsHarness: SettingsHarness }
>({
  settingsHarness: [
    async ({}, use) => {
      const { harness, cleanup } = await createSettingsHarness();
      try {
        await use(harness);
      } finally {
        await cleanup();
      }
    },
    { scope: 'worker', timeout: 180_000 },
  ],
});

export { expect };
