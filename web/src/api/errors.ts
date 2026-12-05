interface ProblemDetails {
  title?: string;
  detail?: string;
  status?: number;
  errors?: Record<string, string[]>;
}

/** Error de la API (ProblemDetails). `fieldErrors` trae los errores de validación por campo. */
export class ApiError extends Error {
  readonly status: number;
  readonly title: string;
  readonly fieldErrors: Record<string, string[]>;

  constructor(status: number, title: string, detail: string, fieldErrors: Record<string, string[]> = {}) {
    super(detail || title);
    this.name = "ApiError";
    this.status = status;
    this.title = title;
    this.fieldErrors = fieldErrors;
  }

  /** Primer error del campo, si lo hay. */
  field(name: string): string | undefined {
    return this.fieldErrors[name]?.[0];
  }

  get hasFieldErrors(): boolean {
    return Object.keys(this.fieldErrors).length > 0;
  }
}

const FALLBACK: Record<number, string> = {
  400: "La petición no es válida.",
  401: "Tu sesión ha caducado.",
  403: "No tienes permiso para realizar esta acción.",
  404: "El recurso no existe.",
  409: "La acción entra en conflicto con el estado actual.",
  429: "Demasiadas peticiones. Inténtalo más tarde.",
};

/** Error de red (fetch rechazado, sin conexión o tiempo agotado). Usa status 0: no es una respuesta HTTP. */
export function networkError(): ApiError {
  return new ApiError(0, "Sin conexión", "No se pudo conectar con el servidor.");
}

/** Convierte las claves del servidor (por si llegan en PascalCase) a camelCase. */
function normalizeErrors(errors: Record<string, string[]> | undefined): Record<string, string[]> {
  const result: Record<string, string[]> = {};
  for (const [key, messages] of Object.entries(errors ?? {})) {
    result[key.charAt(0).toLowerCase() + key.slice(1)] = Array.isArray(messages) ? messages : [String(messages)];
  }
  return result;
}

export async function toApiError(response: Response): Promise<ApiError> {
  let problem: ProblemDetails = {};
  try {
    problem = (await response.json()) as ProblemDetails;
  } catch {
    // Respuesta sin cuerpo JSON (por ejemplo, un error del proxy).
  }
  const status = response.status;
  const detail = problem.detail ?? FALLBACK[status] ?? (status >= 500 ? "Error del servidor. Inténtalo más tarde." : "Error inesperado.");
  return new ApiError(status, problem.title ?? "Error", detail, normalizeErrors(problem.errors));
}
