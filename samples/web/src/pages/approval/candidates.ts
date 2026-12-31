/**
 * 选人名单检索。后端 `/Approval/Runtime/Candidates` 支持 keyword + 魔方内置分页
 * （pageIndex/pageSize）；不要省略分页参数，否则接口按旧行为返回全量用户目录。
 */
import { getApi } from '@/api/http';

export interface CandidatePerson {
  id: number;
  name: string;
  displayName: string;
  departmentId?: number;
}

export interface CandidatePage {
  rows: CandidatePerson[];
  total: number;
}

/** 按关键字分页检索选人名单（单页最多 50 条）。无关键字时返回第一页，用于下拉初次展开。 */
export async function searchCandidates(keyword: string, pageIndex = 1, pageSize = 50): Promise<CandidatePage> {
  const params: Record<string, unknown> = { pageIndex, pageSize };
  const key = keyword.trim();
  if (key) params.keyword = key;
  const env = await getApi<CandidatePerson[]>('/Approval/Runtime/Candidates', params);
  if (env.code !== 0) throw new Error(env.message || '选人名单不可用');
  const rows = env.data || [];
  const page = (env as unknown as { page?: { totalCount?: number } }).page;
  return { rows, total: Number(page?.totalCount ?? rows.length) };
}
