export interface Notice {
  tone: 'success' | 'warning' | 'info';
  text: string;
  runId?: string;
}

export interface AliveRef {
  current: boolean;
}

export interface TestRunState {
  runId: string;
  status: string;
}
