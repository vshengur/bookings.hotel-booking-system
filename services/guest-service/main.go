package main

import (
	"context"
	"errors"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"github.com/gin-gonic/gin"
	guestv1 "github.com/vshengur/bookings.guest-service/gen/guest/v1"
	"google.golang.org/grpc"
	"gorm.io/driver/postgres"
	"gorm.io/gorm"
	"gorm.io/gorm/logger"
)

func openProfiles(dsn, key string, restore bool) (store, error) {
	box, err := profileCipher(key)
	if err != nil {
		return store{}, err
	}
	db, err := gorm.Open(postgres.Open(dsn), &gorm.Config{Logger: logger.Default.LogMode(logger.Silent)})
	if err != nil {
		return store{}, err
	}
	s := store{db, box}
	run := s.migrate
	if restore {
		run = s.restoreLegacy
	}
	if err = s.checkServingDatabase(); err == nil {
		err = run()
	}
	if err != nil {
		if pool, e := db.DB(); e == nil {
			pool.Close()
		}
		return store{}, err
	}
	return s, nil
}

func main() {
	gin.SetMode(gin.ReleaseMode)
	dsn, key := os.Getenv("GUEST_DATABASE_URL"), os.Getenv("GUEST_SERVICE_KEY")
	if len(os.Args) == 2 && os.Args[1] == "reconcile-restore" {
		ctx, cancel := context.WithTimeout(context.Background(), 10*time.Minute)
		defer cancel()
		report, err := reconcileRestore(ctx, dsn, os.Getenv("GUEST_PROFILE_KEY"), os.Getenv("BOOKING_CLOSURES_URL"))
		if err != nil {
			log.Fatal("guest restore reconciliation failed, keep the copy offline")
		}
		log.Printf("guest restore reconciled: closures=%d profiles_removed=%d decisions_removed=%d grants_disabled=%d",
			report.closures, report.profiles, report.decisions, report.disabled)
		return
	}
	if dsn == "" || len(key) < 32 {
		log.Fatal("GUEST_DATABASE_URL and a service key of at least 32 bytes are required")
	}
	dataKey := os.Getenv("GUEST_PROFILE_KEY")
	if dataKey == "" || strings.EqualFold(dataKey, key) {
		log.Fatal("a distinct GUEST_PROFILE_KEY is required")
	}
	restore := len(os.Args) == 2 && os.Args[1] == "restore-legacy-plaintext"
	if len(os.Args) > 1 && !restore {
		log.Fatal("unsupported guest-service command")
	}
	profiles, err := openProfiles(dsn, dataKey, restore)
	if err != nil {
		log.Fatal("guest database initialization failed")
	}
	db, err := profiles.db.DB()
	if err != nil {
		log.Fatal("guest connection pool unavailable")
	}
	defer db.Close()
	if restore {
		log.Print("legacy plaintext schema restored")
		return
	}
	db.SetMaxOpenConns(16)
	a := &api{profiles: profiles, serviceKey: key, authURL: "http://auth-service:8080/validate-token",
		client: &http.Client{Timeout: 5 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}}
	listener, err := net.Listen("tcp", ":9090")
	if err != nil {
		log.Fatal(err)
	}
	rpc := grpc.NewServer(grpc.MaxRecvMsgSize(4096))
	guestv1.RegisterGuestServiceServer(rpc, a)
	httpServer := http.Server{Addr: ":8080", Handler: a.router(), ReadHeaderTimeout: 5 * time.Second,
		ReadTimeout: 10 * time.Second, WriteTimeout: 15 * time.Second, IdleTimeout: 60 * time.Second}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	failures := make(chan error, 2)
	go func() { failures <- rpc.Serve(listener) }()
	go func() { failures <- httpServer.ListenAndServe() }()
	if host := os.Getenv("CONSUL_SERVICE_HOST"); host != "" {
		// Kubernetes injects these variables for the local Consul Service.
		if pod, err := discoverPod(); err == nil {
			port := os.Getenv("CONSUL_SERVICE_PORT")
			if port == "" {
				port = "8500"
			}
			done := make(chan struct{})
			go func() {
				defer close(done)
				pod.watch(ctx, "http://"+net.JoinHostPort(host, port), 30*time.Second)
			}()
			defer func() { stop(); <-done }()
		} else {
			log.Print("Consul disabled: no routable pod address")
		}
	}
	select {
	case err := <-failures:
		if err != nil && !errors.Is(err, http.ErrServerClosed) {
			log.Fatal(err)
		}
	case <-ctx.Done():
	}
	shutdown, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	_ = httpServer.Shutdown(shutdown)
	rpc.Stop()
}
