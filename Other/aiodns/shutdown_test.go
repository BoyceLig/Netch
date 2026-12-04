package main

import (
	"context"
	"net"
	"os"
	"path/filepath"
	"sync"
	"testing"
	"time"

	"github.com/miekg/dns"
)

func localUpstream(t *testing.T) string {
	t.Helper()
	udp, err := net.ListenPacket("udp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	tcp, err := net.Listen("tcp", udp.LocalAddr().String())
	if err != nil {
		udp.Close()
		t.Fatal(err)
	}
	handler := dns.HandlerFunc(func(w dns.ResponseWriter, request *dns.Msg) {
		response := new(dns.Msg)
		response.SetReply(request)
		if len(request.Question) > 0 {
			question := request.Question[0]
			if question.Name == "large.test." {
				if _, ok := w.RemoteAddr().(*net.UDPAddr); ok {
					response.Truncated = true
					_ = w.WriteMsg(response)
					return
				}
			}
			response.Answer = append(response.Answer, &dns.A{
				Hdr: dns.RR_Header{Name: question.Name, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 30},
				A:   net.IPv4(192, 0, 2, 42),
			})
		}
		_ = w.WriteMsg(response)
	})
	for _, server := range []*dns.Server{
		{Listener: tcp, Handler: handler},
		{PacketConn: udp, Handler: handler},
	} {
		ready := make(chan struct{})
		server.NotifyStartedFunc = func() { close(ready) }
		go func(server *dns.Server) { _ = server.ActivateAndServe() }(server)
		select {
		case <-ready:
		case <-time.After(time.Second):
			t.Fatal("local upstream did not start")
		}
		t.Cleanup(func() {
			ctx, cancel := context.WithTimeout(context.Background(), time.Second)
			defer cancel()
			_ = server.ShutdownContext(ctx)
		})
	}
	return tcp.Addr().String()
}

func configureProxy(t *testing.T, upstream, listen string) {
	t.Helper()
	configMu.Lock()
	defer configMu.Unlock()
	Path = ""
	Listen = listen
	CDNS = dnsResolver{}
	ODNS = dnsResolver{}
	if !configureResolver(&CDNS, "udp://"+upstream) || !configureResolver(&ODNS, "udp://"+upstream) {
		t.Fatal("local resolver configuration failed")
	}
	CDNS.Client.Timeout = time.Second
	ODNS.Client.Timeout = time.Second
}

func startProxy(t *testing.T, upstream, listen string) (string, string) {
	t.Helper()
	configureProxy(t, upstream, listen)
	if !aiodns_init() {
		t.Fatal("AioDNS init failed")
	}
	t.Cleanup(aiodns_free)
	return tcpSocket.Addr().String(), udpSocket.LocalAddr().String()
}

func assertQuery(t *testing.T, network, address, name string) {
	t.Helper()
	request := new(dns.Msg)
	request.SetQuestion(name, dns.TypeA)
	client := &dns.Client{Net: network, Timeout: time.Second}
	response, _, err := client.Exchange(request, address)
	if err != nil {
		t.Fatalf("%s query failed: %v", network, err)
	}
	if response == nil || response.Rcode != dns.RcodeSuccess || len(response.Answer) != 1 {
		t.Fatalf("%s query returned an unexpected response: %v", network, response)
	}
	answer, ok := response.Answer[0].(*dns.A)
	if !ok || !answer.A.Equal(net.IPv4(192, 0, 2, 42)) {
		t.Fatalf("unexpected synthetic answer: %v", response.Answer)
	}
}

func stopWithin(t *testing.T, limit time.Duration) time.Duration {
	t.Helper()
	started := time.Now()
	done := make(chan struct{})
	go func() {
		aiodns_free()
		close(done)
	}()
	select {
	case <-done:
		elapsed := time.Since(started)
		t.Logf("Stop completed in %s", elapsed)
		return elapsed
	case <-time.After(limit):
		t.Fatalf("Stop exceeded %s", limit)
		return 0
	}
}

func assertStopped(t *testing.T) {
	t.Helper()
	if tcpSocket != nil || udpSocket != nil || tcpServer != nil || udpServer != nil || mux != nil || logFile != nil {
		t.Fatal("Stop retained active server, socket, mux, or log state")
	}
}

func TestIdleAndPartialTCPConnectionsClosePromptly(t *testing.T) {
	upstream := localUpstream(t)
	for _, partial := range []bool{false, true} {
		name := "idle"
		if partial {
			name = "partial-frame"
		}
		t.Run(name, func(t *testing.T) {
			tcpAddress, udpAddress := startProxy(t, upstream, "127.0.0.1:0")
			assertQuery(t, "udp", udpAddress, "normal.test.")
			connection, err := dns.DialTimeout("tcp", tcpAddress, time.Second)
			if err != nil {
				t.Fatal(err)
			}
			defer connection.Close()
			request := new(dns.Msg)
			request.SetQuestion("normal.test.", dns.TypeA)
			if err := connection.WriteMsg(request); err != nil {
				t.Fatal(err)
			}
			if _, err := connection.ReadMsg(); err != nil {
				t.Fatal(err)
			}
			if partial {
				if _, err := connection.Conn.Write([]byte{0}); err != nil {
					t.Fatal(err)
				}
			}
			stopWithin(t, 2*time.Second)
			assertStopped(t)
			_ = connection.Conn.SetReadDeadline(time.Now().Add(time.Second))
			_, err = connection.Conn.Read(make([]byte, 1))
			if err == nil {
				t.Fatal("TCP client remained readable after Stop")
			}
			if networkError, ok := err.(net.Error); ok && networkError.Timeout() {
				t.Fatalf("TCP client stayed open after Stop: %v", err)
			}
			tcpAddress, udpAddress = startProxy(t, upstream, tcpAddress)
			assertQuery(t, "tcp", tcpAddress, "normal.test.")
			assertQuery(t, "udp", udpAddress, "large.test.")
		})
	}
}

func TestImmediateStopAndSamePortRestart(t *testing.T) {
	upstream := localUpstream(t)
	listen := "127.0.0.1:0"
	for cycle := 0; cycle < 25; cycle++ {
		configureProxy(t, upstream, listen)
		if !aiodns_init() {
			t.Fatalf("cycle %d failed to initialize", cycle)
		}
		listen = tcpSocket.Addr().String()
		if cycle == 0 && aiodns_init() {
			t.Fatal("duplicate Init succeeded")
		}
		stopWithin(t, 2*time.Second)
		assertStopped(t)
		aiodns_free()
	}
	tcpAddress, udpAddress := startProxy(t, upstream, listen)
	assertQuery(t, "tcp", tcpAddress, "normal.test.")
	assertQuery(t, "udp", udpAddress, "normal.test.")
}

func TestShutdownDeadlineAndRestartWithInflightRequests(t *testing.T) {
	upstream := localUpstream(t)
	tcpAddress, udpAddress := startProxy(t, upstream, "127.0.0.1:0")
	entered := make(chan struct{}, 2)
	release := make(chan struct{})
	var releaseOnce sync.Once
	defer releaseOnce.Do(func() { close(release) })
	var handlers sync.WaitGroup
	handlers.Add(2)
	mux.HandleFunc("blocked.test.", func(w dns.ResponseWriter, request *dns.Msg) {
		defer handlers.Done()
		entered <- struct{}{}
		<-release
		response := new(dns.Msg)
		response.SetReply(request)
		_ = w.WriteMsg(response)
	})
	for _, endpoint := range []struct{ network, address string }{{"tcp", tcpAddress}, {"udp", udpAddress}} {
		connection, err := dns.DialTimeout(endpoint.network, endpoint.address, time.Second)
		if err != nil {
			t.Fatal(err)
		}
		defer connection.Close()
		request := new(dns.Msg)
		request.SetQuestion("blocked.test.", dns.TypeA)
		if err := connection.WriteMsg(request); err != nil {
			t.Fatal(err)
		}
	}
	for count := 0; count < 2; count++ {
		select {
		case <-entered:
		case <-time.After(time.Second):
			t.Fatal("synthetic blocking request did not enter its handler")
		}
	}
	elapsed := stopWithin(t, dnsShutdownTimeout+1500*time.Millisecond)
	if elapsed < dnsShutdownTimeout-500*time.Millisecond {
		t.Fatalf("blocked requests did not exercise the shutdown deadline: %s", elapsed)
	}
	assertStopped(t)
	newTCP, newUDP := startProxy(t, upstream, tcpAddress)
	assertQuery(t, "tcp", newTCP, "normal.test.")
	assertQuery(t, "udp", newUDP, "normal.test.")
	releaseOnce.Do(func() { close(release) })
	handlers.Wait()
}

func TestBindFailureLeavesPortsReusable(t *testing.T) {
	upstream := localUpstream(t)
	for _, network := range []string{"tcp", "udp"} {
		t.Run(network, func(t *testing.T) {
			var address string
			var closeBlocker func() error
			if network == "tcp" {
				blocker, err := net.Listen("tcp", "127.0.0.1:0")
				if err != nil {
					t.Fatal(err)
				}
				address, closeBlocker = blocker.Addr().String(), blocker.Close
			} else {
				blocker, err := net.ListenPacket("udp", "127.0.0.1:0")
				if err != nil {
					t.Fatal(err)
				}
				address, closeBlocker = blocker.LocalAddr().String(), blocker.Close
			}
			defer closeBlocker()
			configureProxy(t, upstream, address)
			if aiodns_init() {
				t.Fatal("Init succeeded despite a conflicting listener")
			}
			stopWithin(t, 2*time.Second)
			assertStopped(t)
			_ = closeBlocker()
			tcpAddress, udpAddress := startProxy(t, upstream, address)
			assertQuery(t, "tcp", tcpAddress, "normal.test.")
			assertQuery(t, "udp", udpAddress, "normal.test.")
		})
	}
}

func TestLogAndConfigSurviveStopRestart(t *testing.T) {
	upstream := localUpstream(t)
	path := filepath.Join(t.TempDir(), "AioDNS.log")
	if !configureLog(path) {
		t.Fatal("log initialization failed")
	}
	tcpAddress, udpAddress := startProxy(t, upstream, "127.0.0.1:0")
	assertQuery(t, "udp", udpAddress, "normal.test.")
	stopWithin(t, 2*time.Second)
	assertStopped(t)
	if _, err := os.ReadFile(path); err != nil {
		t.Fatal(err)
	}
	if !configureLog(path) {
		t.Fatal("log reopening failed")
	}
	tcpAddress, udpAddress = startProxy(t, upstream, tcpAddress)
	assertQuery(t, "tcp", tcpAddress, "normal.test.")
	stopWithin(t, 2*time.Second)
	assertStopped(t)
}

func TestStartupErrorDoesNotWaitForReadiness(t *testing.T) {
	done := make(chan error, 1)
	go func() { done <- startDNSServer(&dns.Server{}) }()
	select {
	case err := <-done:
		if err == nil {
			t.Fatal("missing listeners did not produce a startup error")
		}
	case <-time.After(time.Second):
		t.Fatal("startup error left readiness waiting")
	}
}
