import { useQuery } from '@tanstack/react-query';
import { fetchSystemStatus } from '../services/systemApi';

export function useSystemStatus() {
  return useQuery({
    queryKey: ['system-status'],
    queryFn: fetchSystemStatus,
    refetchInterval: 15_000,
    retry: 1,
  });
}
