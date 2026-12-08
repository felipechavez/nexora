//! Límite de frecuencia de ventana deslizante, para que la web remota no pueda inundar el escritorio de avisos.

use std::{
    collections::VecDeque,
    time::{Duration, Instant},
};

pub struct RateLimiter {
    max: usize,
    window: Duration,
    hits: VecDeque<Instant>,
}

impl RateLimiter {
    pub fn new(max: usize, window: Duration) -> Self {
        Self {
            max,
            window,
            hits: VecDeque::new(),
        }
    }

    /// Anota un intento en `now` y dice si cabe en el límite (los rechazados no cuentan).
    pub fn allow(&mut self, now: Instant) -> bool {
        while self
            .hits
            .front()
            .is_some_and(|t| now.saturating_duration_since(*t) >= self.window)
        {
            self.hits.pop_front();
        }
        if self.hits.len() >= self.max {
            return false;
        }
        self.hits.push_back(now);
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn permite_hasta_el_maximo_por_ventana_y_se_recupera() {
        let start = Instant::now();
        let mut limiter = RateLimiter::new(3, Duration::from_secs(60));
        assert!(limiter.allow(start));
        assert!(limiter.allow(start + Duration::from_secs(1)));
        assert!(limiter.allow(start + Duration::from_secs(2)));
        assert!(!limiter.allow(start + Duration::from_secs(3)));
        assert!(!limiter.allow(start + Duration::from_secs(59)));
        // Sale de la ventana el primero: vuelve a haber hueco para uno solo.
        assert!(limiter.allow(start + Duration::from_secs(60)));
        assert!(!limiter.allow(start + Duration::from_secs(60)));
        // El segundo (a 1 s) sale a los 61 s.
        assert!(limiter.allow(start + Duration::from_secs(61)));
        assert!(limiter.allow(start + Duration::from_secs(200)));
    }

    #[test]
    fn los_rechazados_no_alargan_el_bloqueo() {
        let start = Instant::now();
        let mut limiter = RateLimiter::new(1, Duration::from_secs(10));
        assert!(limiter.allow(start));
        for s in 1..10 {
            assert!(!limiter.allow(start + Duration::from_secs(s)));
        }
        assert!(limiter.allow(start + Duration::from_secs(10)));
    }
}
