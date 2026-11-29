/**
 * Wire models — field names match the .NET DTOs as serialised (camelCase),
 * checked against the backend DTO records under
 * Nexus.Application (Agents, Approvals, Executions, Knowledge, Memory,
 * Organizations, Tasks, Workflows), NOT only the Phase 1 contract text. Where the backend differs from the contract it is
 * noted; the backend shape is what the code uses.
 */

export interface Page<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalItems: number;
  totalPages: number;
  hasNextPage: boolean;
  hasPreviousPage: boolean;
}

export interface ApiErrorBody {
  code: string;
  message: string;
  details?: Array<{ field: string; message: string; code: string }>;
  traceId?: string;
  timestamp?: string;
}

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly body: ApiErrorBody | null,
    public readonly correlationId?: string,
  ) {
    super(body?.message ?? `HTTP ${status}`);
    this.name = 'ApiError';
  }

  get code(): string {
    return this.body?.code ?? (this.status === 0 ? 'network_error' : 'internal_error');
  }
}

export interface ListParams {
  page?: number;
  pageSize?: number;
  sort?: string;
  filter?: string;
  search?: string;
  from?: string;
  to?: string;
}

export interface TokenUsage {
  promptTokens: number;
  completionTokens: number;
  totalTokens: number;
}

export interface CostEstimate {
  amount: number;
  currency: string;
  basis: string;
}

export interface ExecutionError {
  code: string;
  message: string;
  stepId?: string | null;
  agentType?: string | null;
  details?: string | null;
}

export interface User {
  id: string;
  email: string;
  fullName: string;
  organizationId: string;
  role: string;
  language: string;
  createdAt: string;
}

export interface AuthResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
  user: User;
}

export interface OrganizationSettings {
  approvalApproverRole: string;
  approvalExpiryHours: number;
  defaultAgentModel: string;
  embeddingModel: string;
}

export interface Organization {
  id: string;
  name: string;
  slug: string;
  defaultLanguage: string;
  timezone: string;
  status: string;
  createdAt: string;
  updatedAt?: string | null;
  settings: OrganizationSettings;
}

export interface Role {
  name: string;
  description?: string | null;
  isSystem?: boolean;
  permissions: string[];
}

export interface Invitation {
  invitationId: string;
  email: string;
  role: string;
  status: string;
  expiresAt: string;
  createdAt: string;
}

export interface AgentLlm {
  provider: string;
  model: string;
  temperature: number;
  maxTokens: number;
}

export interface AgentToolRef {
  tool: string;
  enabled: boolean;
}

export interface Agent {
  id: string;
  organizationId: string;
  agentType: string;
  name: string;
  description?: string | null;
  status: 'draft' | 'active' | 'paused' | 'disabled';
  llm: AgentLlm;
  tools: AgentToolRef[];
  memory: {
    conversationEnabled: boolean;
    workingMemoryEnabled: boolean;
    longTermMemoryEnabled: boolean;
    episodicMemoryEnabled: boolean;
    semanticMemoryEnabled: boolean;
  };
  limits: { tokenBudget: number; timeoutSeconds: number; maxRetries: number; maxIterations: number };
  structuredOutput: { enabled: boolean; schemaName?: string | null };
  createdAt: string;
  updatedAt?: string | null;
}

export interface AgentType {
  type: string;
  name: string;
  description: string;
}

export interface Tool {
  tool: string;
  name: string;
  description: string;
  enabled: boolean;
  config?: Record<string, unknown> | null;
  allowedAgentTypes: string[];
}

export interface WorkflowStep {
  id: string;
  name: string;
  agentId?: string | null;
  agentType: string;
  dependsOn: string[];
  input?: Record<string, unknown> | null;
  requiresApproval: boolean;
  requiresTwoApprovals: boolean;
  approvalKind: string;
  timeoutSeconds?: number | null;
  maxRetries: number;
  condition?: { step: string; field: string; equals: unknown } | null;
}

export interface WorkflowDefinition {
  id: string;
  organizationId: string;
  name: string;
  description?: string | null;
  status: 'draft' | 'active' | 'archived';
  version: number;
  mode: 'sequential' | 'parallel' | 'conditional';
  steps: WorkflowStep[];
  limits: { maxExecutionTimeSeconds: number; maxIterations: number };
  onApprovalExpired: string;
  requiresApproval: boolean;
  createdAt: string;
  updatedAt?: string | null;
  createdBy?: string | null;
}

export type ExecutionStatus =
  | 'queued' | 'running' | 'paused' | 'waiting_approval'
  | 'completed' | 'failed' | 'cancelled' | 'timed_out';

export type StepStatus =
  | 'pending' | 'running' | 'waiting_approval'
  | 'completed' | 'failed' | 'skipped' | 'cancelled';

export interface ExecutionStep {
  stepId: string;
  name?: string | null;
  agentId?: string | null;
  agentType?: string | null;
  status: StepStatus;
  attempt: number;
  startedAt?: string | null;
  completedAt?: string | null;
  output?: unknown;
  error?: ExecutionError | null;
  tokenUsage?: TokenUsage | null;
}

export interface Execution {
  id: string;
  organizationId: string;
  workflowId?: string | null;
  workflowVersion?: number | null;
  workflowName?: string | null;
  userId: string;
  status: ExecutionStatus;
  currentAgentId?: string | null;
  currentAgentType?: string | null;
  currentStepId?: string | null;
  input?: unknown;
  output?: unknown;
  steps: ExecutionStep[];
  tokenUsage: TokenUsage;
  costEstimate: CostEstimate;
  error?: ExecutionError | null;
  startedAt?: string | null;
  completedAt?: string | null;
  createdAt: string;
  updatedAt?: string | null;
}

export interface ExecutionAccepted {
  id: string;
  organizationId: string;
  workflowId?: string | null;
  workflowVersion?: number | null;
  status: string;
  createdAt: string;
}

/**
 * Knowledge document — backend shape (KnowledgeDocumentDto):
 * `title` / `fileSizeBytes` / `fileType` / `originalFileName`.
 * The contract text (§10.1) calls the same fields fileName/sizeBytes;
 * the backend DTO is authoritative here.
 */
export interface KnowledgeDocument {
  id: string;
  organizationId: string;
  title: string;
  originalFileName: string;
  fileType: string;
  contentType: string;
  fileSizeBytes: number;
  language: string;
  version: number;
  status: 'uploaded' | 'processing' | 'indexed' | 'failed';
  chunkCount: number;
  error?: { code: string; message: string } | null;
  uploadedBy: string;
  createdAt: string;
  updatedAt?: string | null;
}

export interface KnowledgeUploadAccepted {
  id: string;
  organizationId: string;
  fileName: string;
  status: string;
  version: number;
  createdAt: string;
}

/** Backend shape (KnowledgeChunkDto): chunkIndex / chunkText, no page. */
export interface KnowledgeChunk {
  id: string;
  documentId: string;
  chunkIndex: number;
  chunkText: string;
  tokenCount: number;
  overlapTokens: number;
  language: string;
  documentVersion: number;
  embeddingModel: string;
  embeddingStatus: string;
  createdAt: string;
}

export interface Citation {
  documentId: string;
  documentName: string;
  documentVersion: number;
  chunkId: string;
  excerpt: string;
  page?: number;
}

export interface KnowledgeAnswer {
  answer: string;
  language: string;
  citations: Citation[];
  tokenUsage?: TokenUsage;
  executionId: string;
}

export interface AskAccepted {
  executionId: string;
  conversationId: string;
  status: string;
  createdAt: string;
}

export interface ConversationMessage {
  id: string;
  role: 'user' | 'assistant' | 'system';
  content: string;
  executionId?: string | null;
  citations?: Citation[] | null;
  createdAt: string;
}

export interface Conversation {
  id: string;
  organizationId: string;
  userId: string;
  title?: string | null;
  language: string;
  createdAt: string;
  updatedAt?: string | null;
  messages?: ConversationMessage[] | null;
  messageCount?: number;
}

export interface MemoryEntry {
  id: string;
  organizationId: string;
  userId?: string | null;
  memoryType: string;
  scope: string;
  title?: string | null;
  contentText: string;
  relevanceScore?: number | null;
  sourceExecutionId?: string | null;
  sourceDocumentId?: string | null;
  expiresAt?: string | null;
  createdAt: string;
}

export interface TaskItem {
  id: string;
  organizationId: string;
  title: string;
  description?: string | null;
  status: 'open' | 'in_progress' | 'completed' | 'cancelled' | 'waiting_approval';
  priority: 'low' | 'normal' | 'high' | 'urgent';
  assigneeId?: string | null;
  createdBy: string;
  executionId?: string | null;
  workflowId?: string | null;
  dueAt?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  completedAt?: string | null;
}

export interface ApprovalPayload {
  summary: string;
  details?: unknown;
  artifact?: unknown;
}

export interface Approval {
  id: string;
  organizationId: string;
  executionId: string;
  workflowId?: string | null;
  stepId?: string | null;
  stepName?: string | null;
  agentType?: string | null;
  status: 'pending' | 'approved' | 'rejected' | 'changes_requested' | 'expired';
  requestedBy: string;
  requestedAt: string;
  expiresAt: string;
  decidedBy?: string | null;
  decidedAt?: string | null;
  decision?: 'approve' | 'reject' | 'request_modification' | null;
  comment?: string | null;
  payload: ApprovalPayload;
  modificationRequest?: { comment: string; requestedChanges?: string | null } | null;
  approvalKind: string;
  requiredApprovals: number;
  approvalsReceived: number;
}

export interface ApprovalAuditEntry {
  id: string;
  approvalId: string;
  actorId?: string | null;
  actorRole?: string | null;
  action: string;
  comment?: string | null;
  createdAt: string;
}

export interface LivenessHealth {
  status: string;
  checks?: Record<string, string>;
  checkedAt?: string;
  [key: string]: unknown;
}

/** Monitoring overview (contract §14.1). Token usage and cost are the same values as on executions (§9.2). */
export interface MonitoringOverview {
  organizationId: string;
  period: { from: string; to: string };
  executions: { total: number; completed: number; failed: number; cancelled: number; running: number };
  tokenUsage: { promptTokens: number; completionTokens: number; totalTokens: number };
  costEstimate: { amount: number; currency: string; basis: string };
  approvals: { pending: number; approved: number; rejected: number; expired: number };
  knowledge: { documents: number; indexed: number; failed: number; chunks: number };
  agents: { active: number; paused: number; disabled: number };
}

/** One audit-log entry (contract §14.2). actorType is user | system. */
export interface MonitoringAuditLogEntry {
  id: string;
  organizationId?: string | null;
  actorId?: string | null;
  actorType: string;
  action: string;
  resourceType?: string | null;
  resourceId?: string | null;
  details?: unknown;
  createdAt: string;
}
