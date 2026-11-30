package bridge

import (
	"net/http"
	"strings"
)

// PublicHandler exposes only the phone website. The desktop control API is
// deliberately absent, even if a caller supplies a valid admin credential.
func (s *Server) PublicHandler(origin string) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.HasPrefix(r.URL.Path, "/control") {
			http.NotFound(w, r)
			return
		}
		if "https://"+r.Host != origin {
			fail(w, http.StatusMisdirectedRequest, "访问地址无效。")
			return
		}
		s.ServeHTTP(w, r)
	})
}
