export type InputMode = 'Individual' | 'Combined' | 'Mixed';
export type OutputMode = 'Original' | 'Enhanced' | 'Both';
export type PageMode = 'Single' | 'Multiple' | 'Both';
export type CutType = 'Straight' | 'Irregular' | 'Mixed';
export type ProjectStatus =
  | 'Draft'
  | 'Uploading'
  | 'Processing'
  | 'ReviewRequired'
  | 'Reconstructed'
  | 'Exported'
  | 'Failed'
  | 'Archived';
export type PageStatus = 'Draft' | 'Ready' | 'Processing' | 'ReviewRequired' | 'Completed' | 'Failed';
export type SortDirection = 'Asc' | 'Desc';

export interface ProjectSummaryStats {
  totalProjects: number;
  activeProjects: number;
  reconstructedProjects: number;
  archivedProjects: number;
}

export interface ProjectDetail {
  id: string;
  userId: string;
  name: string;
  description: string | null;
  inputMode: InputMode;
  outputMode: OutputMode;
  pageMode: PageMode;
  cutType: CutType;
  contentTypes: string[];
  defaultPageSize: string;
  defaultPageWidth: number;
  defaultPageHeight: number;
  status: ProjectStatus;
  isArchived: boolean;
  pageCount: number;
  createdAt: string;
  updatedAt: string;
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasNextPage: boolean;
  hasPreviousPage: boolean;
}

export interface DocumentPage {
  id: string;
  projectId: string;
  pageNumber: number;
  pageSize: string | null;
  width: number | null;
  height: number | null;
  status: PageStatus;
  createdAt: string;
  updatedAt: string;
}

export interface CreateProjectRequest {
  name: string;
  description?: string | null;
  inputMode: InputMode;
  outputMode: OutputMode;
  pageMode: PageMode;
  cutType: CutType;
  contentTypes: string[];
  defaultPageSize: string;
  defaultPageWidth?: number | null;
  defaultPageHeight?: number | null;
  initialPageCount: number;
}

export interface UpdateProjectRequest {
  name: string;
  description?: string | null;
  inputMode: InputMode;
  outputMode: OutputMode;
  pageMode: PageMode;
  cutType: CutType;
  contentTypes: string[];
  defaultPageSize: string;
  defaultPageWidth?: number | null;
  defaultPageHeight?: number | null;
}

export interface ProjectListParams {
  page?: number;
  pageSize?: number;
  sortBy?: 'updatedAt' | 'createdAt' | 'name' | 'status';
  sortDirection?: SortDirection;
  search?: string;
  status?: ProjectStatus | '';
  includeArchived?: boolean;
}

export interface CreatePageRequest {
  pageNumber?: number;
  pageSize?: string;
  width?: number | null;
  height?: number | null;
}

export interface UpdatePageRequest {
  pageNumber?: number;
  pageSize?: string;
  width?: number | null;
  height?: number | null;
  status?: PageStatus;
}
