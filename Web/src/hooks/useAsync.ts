import { useState, useEffect, useCallback, useRef } from 'react';
import { ApiException } from '../api/client';

interface AsyncState<T> {
  data: T | null;
  loading: boolean;
  error: string | null;
  validationErrors: Record<string, string[]> | null;
}

/**
 * Hook for data fetching with loading / error states.
 * Re-fetches when `deps` change.
 */
export function useAsync<T>(
  fetcher: () => Promise<T>,
  deps: unknown[] = []
): AsyncState<T> & { refetch: () => void } {
  const [state, setState] = useState<AsyncState<T>>({
    data: null, loading: true, error: null, validationErrors: null,
  });

  const fetcherRef = useRef(fetcher);
  fetcherRef.current = fetcher;

  const run = useCallback(() => {
    setState(s => ({ ...s, loading: true, error: null, validationErrors: null }));
    fetcherRef.current()
      .then(data => setState({ data, loading: false, error: null, validationErrors: null }))
      .catch((err: unknown) => {
        if (err instanceof ApiException) {
          setState({
            data: null, loading: false,
            error: err.error.detail ?? err.error.title,
            validationErrors: err.error.errors ?? null,
          });
        } else {
          setState({ data: null, loading: false, error: String(err), validationErrors: null });
        }
      });
  }, []);

  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { run(); }, deps);

  return { ...state, refetch: run };
}

/**
 * Hook for mutations (POST/PUT) with manual trigger.
 */
export function useMutation<TInput, TOutput>(
  mutator: (input: TInput) => Promise<TOutput>
): {
  mutate: (input: TInput) => Promise<TOutput | null>;
  loading: boolean;
  error: string | null;
  validationErrors: Record<string, string[]> | null;
  reset: () => void;
} {
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [validationErrors, setValidationErrors] = useState<Record<string, string[]> | null>(null);

  const mutate = useCallback(async (input: TInput): Promise<TOutput | null> => {
    setLoading(true);
    setError(null);
    setValidationErrors(null);
    try {
      const result = await mutator(input);
      setLoading(false);
      return result;
    } catch (err: unknown) {
      setLoading(false);
      if (err instanceof ApiException) {
        setError(err.error.detail ?? err.error.title);
        setValidationErrors(err.error.errors ?? null);
      } else {
        setError(String(err));
      }
      return null;
    }
  }, [mutator]);

  const reset = useCallback(() => {
    setError(null);
    setValidationErrors(null);
  }, []);

  return { mutate, loading, error, validationErrors, reset };
}
